using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Only the opaque id is persisted. Neither a command line nor an executable
    // supplied by a user, a saved game selection or a scan result is executed directly.
    internal static class GameEntry
    {
        private const string SteamKey = @"SOFTWARE\Valve\Steam";
        private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovalKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private static readonly RegistryHive[] Hives = { RegistryHive.LocalMachine, RegistryHive.CurrentUser };
        private static readonly RegistryView[] Views = { RegistryView.Registry64, RegistryView.Registry32 };

        internal static bool IsId(string id)
        {
            if (id == null || id.Length != 32) return false;
            foreach (char c in id)
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        private static bool ValidAppId(string text)
        {
            if (String.IsNullOrEmpty(text) || text.Length > 10 || text[0] == '0') return false;
            foreach (char c in text) if (c < '0' || c > '9') return false;
            uint number;
            return UInt32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
        }

        private static string Canonical(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            path = path.Trim().Replace('/', '\\');
            if (path.Length < 3 || !Char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.IndexOf(':', 2) != -1 || path.IndexOfAny(Path.GetInvalidPathChars()) != -1) return null;
            string full = Path.GetFullPath(path).TrimEnd('\\');
            return full.Length > 3 ? full : null;
        }

        internal static string Id(GameInfo game)
        {
            if (game == null) return "";
            string identity;
            if (ValidAppId(game.SteamId)) identity = "steam:" + game.SteamId;
            else
            {
                string root;
                try { root = Canonical(game.Root); }
                catch (Exception) { return ""; }
                if (root == null) return "";
                identity = "root:" + root.ToUpperInvariant();
            }
            using (var hash = SHA256.Create())
            {
                byte[] digest = hash.ComputeHash(Encoding.UTF8.GetBytes(identity));
                return BitConverter.ToString(digest, 0, 16).Replace("-", "").ToLowerInvariant();
            }
        }

        private static bool LocalExecutable(string path)
        {
            if (path == null || new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed) return false;
            if (!Same.Equals(Path.GetExtension(path), ".exe")) return false;
            // Inspect parents first, avoiding network access through a nested junction.
            string current = path.Substring(0, 3);
            foreach (string part in path.Substring(3).Split('\\'))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;
            }
            return File.Exists(path);
        }

        internal static bool Trusted(string path)
        {
            try
            {
                string full = Canonical(path);
                if (!LocalExecutable(full)) return false;
                using (var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return !String.IsNullOrWhiteSpace(ClientInfo.VerifiedPublisher(file));
            }
            catch (Exception) { return false; }
        }

        private static bool PublisherOK(FileStream file, bool steam)
        {
            string publisher = ClientInfo.VerifiedPublisher(file);
            if (String.IsNullOrWhiteSpace(publisher)) return false;
            if (!steam) return true;
            if (!Same.Equals(publisher, "Valve Corp.") && !Same.Equals(publisher, "Valve Corporation")) return false;
            return Same.Equals(FileVersionInfo.GetVersionInfo(file.Name).OriginalFilename, "steam.exe");
        }

        private static string SteamPath()
        {
            foreach (var hive in Hives)
                foreach (var view in Views)
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var key = root.OpenSubKey(SteamKey))
                    {
                        if (key == null) continue;
                        string folder = key.GetValue(hive == RegistryHive.LocalMachine ? "InstallPath" : "SteamPath") as string;
                        string path = String.IsNullOrWhiteSpace(folder) ? null :
                            GameCatalog.Local(Path.Combine(folder.Trim().Trim('"'), "Steam.exe"), false);
                        if (path != null) return path;
                        string command = key.GetValue("SteamExe") as string;
                        path = GameCatalog.Local(ClientInfo.CommandPath(command), false);
                        if (path != null && Same.Equals(Path.GetFileName(path), "Steam.exe")) return path;
                    }
                }
            return null;
        }

        private static bool RegisteredLauncher(string folder, string launcher)
        {
            if (launcher == null || !Same.Equals(Path.GetExtension(launcher), ".exe") ||
                GameCatalog.Launcher(folder, launcher) == null) return false;
            foreach (var hive in Hives)
                foreach (var view in Views)
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var list = root.OpenSubKey(Uninstall))
                    {
                        if (list == null) continue;
                        foreach (string name in list.GetSubKeyNames())
                        {
                            if (name.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase) || Same.Equals(name, "ACLOS")) continue;
                            try
                            {
                                using (var product = list.OpenSubKey(name))
                                {
                                    if (product == null || String.IsNullOrWhiteSpace(product.GetValue("DisplayName") as string)) continue;
                                    string location = product.GetValue("InstallLocation") as string;
                                    if (String.IsNullOrWhiteSpace(location) ||
                                        !Same.Equals(Canonical(Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'))), folder)) continue;
                                    string icon = ClientInfo.CommandPath(product.GetValue("DisplayIcon") as string);
                                    if (Same.Equals(Canonical(icon), launcher)) return true;
                                }
                            }
                            catch (ArgumentException) { }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                            catch (System.Security.SecurityException) { }
                            catch (NotSupportedException) { }
                        }
                    }
            return false;
        }

        private static string Resolve(GameInfo game)
        {
            if (game == null || game.IsValorant) return null;
            string root = GameCatalog.Local(game.Root, true);
            if (root == null) return null;
            string evidence = GameCatalog.Local(game.Evidence, false);
            if (evidence == null || !evidence.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            if (!String.IsNullOrEmpty(game.SteamId))
            {
                if (!ValidAppId(game.SteamId)) return null;
                string common = Path.GetDirectoryName(root);
                if (!Same.Equals(Path.GetFileName(common), "common")) return null;
                string apps = Path.GetDirectoryName(common);
                if (!Same.Equals(Path.GetFileName(apps), "steamapps") ||
                    GameCatalog.Local(Path.Combine(apps, "appmanifest_" + game.SteamId + ".acf"), false) == null) return null;
                return SteamPath();
            }
            string launcher = GameCatalog.Local(game.Launcher, false);
            return RegisteredLauncher(root, launcher) ? launcher : null;
        }

        internal static bool Eligible(GameInfo game)
        {
            try
            {
                string path = Resolve(game);
                if (path == null) return false;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return PublisherOK(file, ValidAppId(game.SteamId));
            }
            catch (Exception) { return false; }
        }

        private static bool Selected(string id)
        {
            string helper = InstallLocation.Helper;
            var entry = Assembly.GetEntryAssembly();
            if (entry == null || !Same.Equals(helper, entry.Location)) return false;
            string name = "LocalAceSwitch.Game." + id;
            string command = "\"" + helper + "\" game " + id;
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var run = root.OpenSubKey(RunKey))
            using (var approval = root.OpenSubKey(ApprovalKey))
            {
                if (run == null || !String.Equals(run.GetValue(name, null,
                    RegistryValueOptions.DoNotExpandEnvironmentNames) as string, command, StringComparison.Ordinal)
                    || run.GetValueKind(name) != RegistryValueKind.String) return false;
                object status = approval == null ? null : approval.GetValue(name);
                if (status == null) return true;
                byte[] bytes = status as byte[];
                if (bytes == null || bytes.Length != 12) return false;
                int flag = BitConverter.ToInt32(bytes, 0);
                return flag == 2 || flag == 6;
            }
        }

        internal static bool Ready()
        {
            if (InstallLocation.PausePending) return false;
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var driver = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ACE-BOOT"))
            {
                if (driver == null || !Object.Equals(driver.GetValue("Start"), 1)) return false;
            }
            using (var service = new ServiceController("ACE-BOOT"))
                if (service.Status != ServiceControllerStatus.Running)
                    throw new Refused("ACE 驱动尚未运行，请打开「ACE 模式切换」核对本次开机状态。");
            return true;
        }

        internal static bool AlreadyRunning(GameInfo game, string path)
        {
            if (ValidAppId(game.SteamId))
            {
                // Steam itself commonly starts at sign-in. Check the individual app.
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var steam = root.OpenSubKey(SteamKey))
                using (var app = root.OpenSubKey(SteamKey + @"\Apps\" + game.SteamId))
                    return (app != null && Object.Equals(app.GetValue("Running"), 1)) ||
                        (steam != null && Convert.ToString(steam.GetValue("RunningAppID"), CultureInfo.InvariantCulture) == game.SteamId);
            }

            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            var matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
            try
            {
                foreach (var process in matches)
                {
                    try
                    {
                        if (process.SessionId == session && Same.Equals(process.MainModule.FileName, path)) return true;
                    }
                    catch (InvalidOperationException) { } // Exited during enumeration.
                    catch (Win32Exception) { return true; } // Avoid a duplicate elevated launcher.
                }
                return false;
            }
            finally { foreach (var process in matches) process.Dispose(); }
        }

        private sealed class Refused : InvalidOperationException
        {
            internal Refused(string reason) : base(reason) { }
        }

        private static void LaunchChecked(string id)
        {
            if (!Selected(id)) throw new Refused("游戏自启项已取消或命令不匹配，请在「ACE 模式切换」中重新核对。");
            // The registration survives a switch to daily mode. That is a normal no-op.
            if (!Ready()) return;

            GameInfo selected = null;
            var games = GameCatalog.Scan();
            foreach (GameInfo game in games)
            {
                if (!String.Equals(Id(game), id, StringComparison.Ordinal)) continue;
                if (selected != null) throw new Refused("发现重复的游戏安装记录，请核对后重新选择。");
                selected = game;
            }
            string path = Resolve(selected);
            if (path == null) throw new Refused("找不到已登记的游戏启动器，请检查安装并重新选择自启游戏。");
            bool steam = ValidAppId(selected.SteamId);
            if (!steam && games.Exists(g => g != selected && Same.Equals(g.Launcher, path)))
                throw new Refused("多款游戏共用此启动器，已停止自动打开，请在官方平台中管理。");
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!PublisherOK(file, steam)) throw new Refused("游戏启动器未通过数字签名检查，请用官方客户端修复。");
                if (AlreadyRunning(selected, path)) return;
                // Rescan may take several seconds. Do not act on a stale sign-in request.
                if (!Same.Equals(path, Resolve(selected)) || !Selected(id) || !Ready())
                    throw new Refused("检查期间启动设置已变化，本次登录未打开游戏。");
                StretchChoice.Open(id,delegate {
                    if(!Same.Equals(path,Resolve(selected)) || !Selected(id) || !Ready() || AlreadyRunning(selected,path))
                        throw new Refused("启动项已变化或游戏已打开。");
                    using (var started = Process.Start(new ProcessStartInfo(path)
                    {
                        Arguments = steam ? "-applaunch " + selected.SteamId : "",
                        WorkingDirectory = Path.GetDirectoryName(path),
                        UseShellExecute = true
                    })) { }
                });
            }
        }

        internal static void Launch(string id)
        {
            if (!IsId(id)) throw new Refused("游戏标识无效，请在「ACE 模式切换」中重新选择。");
            try
            {
                using (var mutex = new Mutex(false, @"Local\LocalAceSwitch.Game." + id))
                {
                    bool held;
                    try { held = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { held = true; }
                    if (!held) return;
                    try { LaunchChecked(id); }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (Refused) { throw; }
            catch (Win32Exception ex)
            {
                throw new Refused(ex.NativeErrorCode == 1223 ? "已取消游戏启动器的 Windows 权限提示。"
                    : "Windows 未能完成游戏启动检查，错误代码 " + ex.NativeErrorCode + "。");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法核对游戏自启项，请打开「ACE 模式切换」检查安装和启动设置。", ex);
            }
        }
    }
}
