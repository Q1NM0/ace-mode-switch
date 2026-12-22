using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using WixToolset.Dtf.WindowsInstaller;

namespace LocalAceSetup
{
    public static class Locations
    {
        private static string First(params string[] options)
        {
            return options.First(t => !String.IsNullOrEmpty(t)).TrimEnd('\\');
        }
        private static bool CanCreateShortcut(bool registered)
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                "ACE 模式切换.lnk");
            return !Directory.Exists(path) && (registered || !File.Exists(path));
        }
        [CustomAction]
        public static ActionResult ChooseLocations(Session session)
        {
            string program = First(session["ACEAPPDIR"], LocationRules.Registered("ProgramPath"), LocationRules.DefaultProgram);
            string data = First(session["ACEDATADIR"], LocationRules.Registered("DataPath"), LocationRules.DefaultData);
            bool upgrading = !String.IsNullOrEmpty(session["ACE_OLDER"]);
            bool registered = upgrading && LocationRules.Registered("DesktopShortcut") == "1";
            bool shortcut = LocationDialog.DesktopRequested(session["ACEDESKTOP"], upgrading, registered);
            bool accepted = false;
            Exception failure = null;
            var thread = new Thread(new ThreadStart(delegate {
                try
                {
                    Application.EnableVisualStyles();
                    using (var dialog = new LocationDialog(program,data,upgrading))
                    {
                        dialog.ConfigureDesktop(CanCreateShortcut(registered),shortcut);
                        if (dialog.ShowDialog() != DialogResult.OK) return;
                        program = dialog.ProgramPath;
                        data = dialog.DataPath;
                        shortcut = dialog.DesktopShortcut;
                        accepted = true;
                    }
                }
                catch (Exception ex) { failure = ex; }
            }));
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) { session.Log("ACE_PICKER_FAILED " + failure.GetType().Name); return ActionResult.Failure; }
            if (!accepted) return ActionResult.UserExit;
            session["ACEAPPDIR"] = program;
            session["ACEDATADIR"] = data;
            session["ACEDESKTOP"] = shortcut ? "1" : "0";
            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult ResolveLocations(Session session)
        {
            try
            {
                string oldApp = LocationRules.Registered("ProgramPath");
                string oldData = LocationRules.Registered("DataPath");
                bool maintenance = !String.IsNullOrEmpty(session["Installed"]);
                string program = First(maintenance ? "" : session["ACEAPPDIR"], oldApp, LocationRules.DefaultProgram);
                string data = First(maintenance ? "" : session["ACEDATADIR"], oldData, LocationRules.DefaultData);
                if (!maintenance)
                {
                    bool upgrading = !String.IsNullOrEmpty(session["ACE_OLDER"]);
                    string notes = InstallPreflight.Check(program,data,upgrading);
                    if (!String.IsNullOrEmpty(notes)) session.Log("ACE_PREFLIGHT_NOTICE " + notes);
                    program = LocationRules.Clean(program);
                    data = LocationRules.Clean(data);
                    // Quiet installs skip ChooseLocations. Apply the same defaults here,
                    // without overwriting an explicit choice from the dialog or command line.
                    string request = session["ACEDESKTOP"];
                    bool registered = upgrading && LocationRules.Registered("DesktopShortcut") == "1";
                    bool shortcut = LocationDialog.DesktopRequested(request, upgrading, registered);
                    if (shortcut && !CanCreateShortcut(registered))
                    {
                        if (request == "1")
                            throw new IOException("桌面存在同名文件，请取消桌面快捷方式。");
                        shortcut = false;
                    }
                    session["ACEDESKTOP"] = shortcut ? "1" : "0";
                }
                else session["ACEDESKTOP"] = LocationRules.Registered("DesktopShortcut") == "1" ? "1" : "0";
                string history = LocationRules.Registered("PreviousApps");
                if (oldApp.Length != 0 && !LocationRules.Same(oldApp,program))
                    history = String.Join("|",new [] { oldApp }.Concat(history.Split('|'))
                        .Where(p => p.Length > 3 && !LocationRules.Same(p,program))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Take(24));
                session["PreviousApps"] = history;
                session["PreviousData"] = maintenance || LocationRules.Same(oldData,data) ?
                    LocationRules.Registered("PreviousData") : oldData;
                session["AppFolder"] = program + "\\";
                session["DataFolder"] = data + "\\";
                return ActionResult.Success;
            }
            catch (PreflightException ex)
            {
                session.Log("ACE_LOCATION_FAILED " + ex.Code + " " + ex.Message);
                return ActionResult.Failure;
            }
            catch (Exception ex)
            {
                session.Log("ACE_LOCATION_FAILED " + ex.Message);
                return ActionResult.Failure;
            }
        }

        // Both actions are invoked only by buttons on terminal UI dialogs.
        // They must never change the result of the completed MSI transaction.
        [CustomAction]
        public static ActionResult ExplainFailure(Session session)
        {
            string report = SetupResult.FailureReport(0,SetupResult.ReadLog(session["MsiLogFileLocation"]));
            SetupResult.ShowFailure(report,report);
            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult OpenInstalledApp(Session session)
        {
            const string fallback = "安装已完成。稍后可从开始菜单打开「ACE 模式切换」。";
            try
            {
                string folder = LocationRules.Registered("ProgramPath");
                if (folder.Length < 3 || !LocationRules.Same(folder,session["AppFolder"].TrimEnd('\\')))
                    throw new InvalidDataException();
                string path = Path.Combine(folder,"AceModeSwitch.exe");
                using (var file = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if (!SetupResult.Matches(file,session["AceMainDigest"])) throw new InvalidDataException();
                    var start = new System.Diagnostics.ProcessStartInfo(path) {
                        WorkingDirectory = folder, UseShellExecute = true
                    };
                    using (var process = System.Diagnostics.Process.Start(start)) { }
                }
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                MessageBox.Show((e.NativeErrorCode == 1223 ? "已取消打开软件。" : "无法启动软件。") + fallback,
                    "ACE 模式切换", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception)
            {
                MessageBox.Show("未能核对安装位置或主程序，已停止启动。请检查安装文件。", "ACE 模式切换",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return ActionResult.Success;
        }
    }
}
