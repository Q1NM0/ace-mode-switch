// Compile with LocationDialog.cs only, /define:LOCATION_DIALOG_TESTS and references
// to System.Windows.Forms.dll and System.Drawing.dll. Pass a PNG output directory.
// No installer, registry or application settings are used.
#if LOCATION_DIALOG_TESTS
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace LocalAceSetup
{
    internal static class InstallPreflight
    {
        internal static int Calls;
        internal static string Program, Data;
        internal static bool Upgrading;

        internal static string Check(string program, string data, bool upgrading)
        {
            ++Calls;
            Program = program;
            Data = data;
            Upgrading = upgrading;
            return "";
        }
    }

    internal static class LocationDialogTests
    {
        private static int clipped;
        private static T Get<T>(Control parent, string name) where T : Control
        {
            return (T)parent.Controls.Find(name, true)[0];
        }

        private static void Require(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException(what);
        }

        private static void Inspect(Control parent)
        {
            foreach (Control item in parent.Controls)
            {
                if (item is Label)
                {
                    int height = item.GetPreferredSize(new Size(item.Width, 0)).Height;
                    if (height > item.Height + 1)
                    {
                        ++clipped;
                        Console.Error.WriteLine("Clipped label " + item.Text + " needs " + height + ", has " + item.Height);
                    }
                }
                if (item is Button || item is TextBox || item is ComboBox || item is CheckBox)
                {
                    Require(parent.DisplayRectangle.Contains(item.Bounds), "Hidden control " + item.Name);
                    Require(item.AccessibleName != null || !String.IsNullOrWhiteSpace(item.Text), "No name " + item.Name);
                }
                if (parent.Name.EndsWith("Card", StringComparison.Ordinal) || parent.Name == "Actions")
                {
                    Require(parent.ClientRectangle.Contains(item.Bounds), "Out of bounds " + item.Name);
                    foreach (Control other in parent.Controls)
                        if (item != other)
                            Require(!item.Bounds.IntersectsWith(other.Bounds), "Overlap " + item.Name + " and " + other.Name);
                }
                Inspect(item);
            }
        }

        private static void VerifyBrowse()
        {
            const string original = @"D:\自定义 程序";
            const string data = @"D:\自定义 存档";
            Require(LocationDialog.TargetForSelection(@"D:\", original, true) == @"D:\Program Files\Local ACE Mode Switch", "Drive root, program");
            Require(LocationDialog.TargetForSelection(@"D:\", data, false) == @"D:\Local ACE Mode Switch Data", "Drive root, data");
            Require(LocationDialog.TargetForSelection(@"C:\工具 目录\", original, true) == @"C:\工具 目录\Local ACE Mode Switch", "Subfolder, program");
            Require(LocationDialog.TargetForSelection(@"C:\工具 目录", data, false) == @"C:\工具 目录\Local ACE Mode Switch Data", "Subfolder, data");
            Require(LocationDialog.TargetForSelection(@"D:\Local ACE Mode Switch\", original, true) == @"D:\Local ACE Mode Switch", "No duplicate program folder");
            Require(LocationDialog.TargetForSelection(@"D:\local ace mode switch DATA", data, false) == @"D:\local ace mode switch DATA", "No duplicate data folder");
            Require(LocationDialog.TargetForSelection(original + @"\", original, true) == original, "Registered program");
            Require(LocationDialog.TargetForSelection(data, data + @"\", false) == data, "Registered data");
            bool rejected = false;
            try { LocationDialog.TargetForSelection(@"\\server\share", data, false); }
            catch (IOException) { rejected = true; }
            Require(rejected, "Network path");
            Console.WriteLine("PASS browse");
        }

        private static void Picture(LocationDialog form, string directory, string filename)
        {
            Control layout = Get<Panel>(form, "Layout");
            using (Bitmap shot = new Bitmap(layout.Width, layout.Height))
            {
                layout.DrawToBitmap(shot, layout.ClientRectangle);
                shot.Save(Path.Combine(directory, filename + ".png"), ImageFormat.Png);
            }
        }

        private static void VerifyDesktop(string request, bool upgrading, bool registered, bool available, bool expected)
        {
            using (var form = new LocationDialog(null, null, upgrading, 1f, new Size(1280, 720)))
            {
                form.ConfigureDesktop(available, LocationDialog.DesktopRequested(request, upgrading, registered));
                var shortcut = Get<CheckBox>(form, "DesktopShortcut");
                Require(shortcut.Enabled == available && shortcut.Checked == expected, "Wrong desktop shortcut selection");
                Require(available || shortcut.Text.Contains("同名"), "Missing shortcut conflict message");
                var menu = Get<CheckBox>(form, "MenuShortcut");
                Require(menu.Checked && !menu.Enabled, "Missing required Start menu shortcut");
            }
        }

        private static void VerifyShortcutChoices()
        {
            VerifyDesktop("", false, false, true, true);
            VerifyDesktop("0", false, false, true, false);
            VerifyDesktop(null, true, false, true, false);
            VerifyDesktop("", true, true, true, true);
            VerifyDesktop("0", true, true, true, false);
            VerifyDesktop("1", true, false, true, true);
            VerifyDesktop("", false, false, false, false);
            VerifyDesktop("1", true, false, false, false);
            Console.WriteLine("PASS desktop defaults, explicit choices, previous preferences and name conflicts");
        }

        private static void Run(string directory, string suffix, float scale, Size screen, bool upgrade)
        {
            const string oldProgram = @"C:\Program Files\Local ACE Mode Switch";
            const string oldData = @"D:\Local ACE Mode Switch Data";
            using (LocationDialog form = new LocationDialog(upgrade ? oldProgram : null, upgrade ? oldData : "", upgrade, scale, screen))
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                Application.DoEvents();
                TextBox program = Get<TextBox>(form, "ProgramPath");
                TextBox data = Get<TextBox>(form, "DataPath");
                ComboBox pDrive = Get<ComboBox>(form, "ProgramDrive");
                ComboBox dDrive = Get<ComboBox>(form, "DataDrive");
                CheckBox desktop = Get<CheckBox>(form, "DesktopShortcut");
                CheckBox menu = Get<CheckBox>(form, "MenuShortcut");
                Require(desktop.Checked == !upgrade && desktop.Enabled && !form.DesktopShortcut, "Default desktop shortcut on fresh install only");
                Require(menu.Checked && !menu.Enabled, "Menu shortcut required");
                string tip = Get<Label>(form, "NextSteps").Text;
                Require(Get<Label>(form, "Preflight").Text.Contains("预检"), "Missing preflight explanation");
                Require(tip.Contains("Windows") && tip.Contains("可选择打开"), "Missing installer and launch information");
                string initialProgram = program.Text, initialData = data.Text;
                string root = Path.GetPathRoot(Environment.SystemDirectory);
                Require(initialProgram == (upgrade ? oldProgram : root + oldProgram.Substring(3)), "Initial program");
                Require(initialData == (upgrade ? oldData : root + oldData.Substring(3)), "Initial data");
                Require(pDrive.Items.Count > 0 && pDrive.Items.Count == dDrive.Items.Count, "Missing drives");
                Picture(form, directory, suffix);
                Inspect(form);
                Panel choices = Get<Panel>(form, "Choices");
                if (choices.VerticalScroll.Visible)
                {
                    choices.AutoScrollPosition = new Point(0, choices.DisplayRectangle.Height);
                    Require(choices.ClientRectangle.Contains(desktop.Bounds), "Shortcut unreachable");
                    Picture(form, directory, suffix + "-scrolled");
                    choices.AutoScrollPosition = Point.Empty;
                }
                string alternate = pDrive.Items[0].ToString() == "D:" ? "C:" : "D:";
                if (!pDrive.Items.Contains(alternate)) { pDrive.Items.Add(alternate); dDrive.Items.Add(alternate); }
                string baseDrive = pDrive.Items[0].ToString();
                pDrive.SelectedIndex = 0;
                pDrive.SelectedItem = alternate;
                Require(program.Text == alternate + oldProgram.Substring(2) && data.Text == initialData, "Independent program drive");
                dDrive.SelectedIndex = 0;
                dDrive.SelectedItem = alternate;
                Require(data.Text == alternate + oldData.Substring(2) && program.Text == alternate + oldProgram.Substring(2), "Independent data drive");
                program.Text = baseDrive + @"\游戏 助手\开关";
                Require(pDrive.Text == baseDrive, "Path -> drive");
                pDrive.SelectedItem = alternate;
                Require(program.Text == alternate + @"\游戏 助手\开关", "Keep custom folder suffix");
                data.Text = "x";
                Require(dDrive.SelectedIndex == -1, "Omit incomplete volume");
                dDrive.SelectedItem = alternate;
                Require(data.Text == alternate + oldData.Substring(2), "Restore default suffix");
                Get<Button>(form, "Reset").PerformClick();
                Require(program.Text == initialProgram && data.Text == initialData, "Reset");
                int before = InstallPreflight.Calls;
                if (upgrade) desktop.Checked = suffix != "large";
                if (upgrade || suffix == "install" || suffix == "opt-out")
                {
                    if (upgrade)
                    {
                        program.Text = alternate + @"\我的 工具\ACE";
                        data.Text = baseDrive + @"\备份 存档\ACE";
                    }
                    else if (suffix == "opt-out") desktop.Checked = false;
                    Get<Button>(form, "Confirm").PerformClick();
                    Require(form.DialogResult == DialogResult.OK && InstallPreflight.Calls == before + 1, "Check before accepting");
                    Require(InstallPreflight.Program == program.Text && InstallPreflight.Data == data.Text &&
                        InstallPreflight.Upgrading == upgrade, "Check arguments");
                    Require(form.ProgramPath == program.Text && form.DataPath == data.Text, "Return selected folders");
                    Require(form.DesktopShortcut == desktop.Checked, "Return desktop shortcut choice");
                }
                else
                {
                    Get<Button>(form, "Cancel").PerformClick();
                    Require(form.DialogResult == DialogResult.Cancel && InstallPreflight.Calls == before && !form.DesktopShortcut, "Cancel");
                }
            }
            Console.WriteLine("PASS " + suffix);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = System.Text.Encoding.UTF8;
                Application.EnableVisualStyles();
                string output = Path.GetFullPath(args[0]);
                Directory.CreateDirectory(output);
                VerifyBrowse();
                VerifyShortcutChoices();
                Run(output, "install", 1f, new Size(1280, 720), false);
                Run(output, "opt-out", 1f, new Size(1280, 720), false);
                Run(output, "cancel", 1f, new Size(1280, 720), false);
                Run(output, "upgrade", 1f, new Size(1280, 720), true);
                Run(output, "medium", 1.25f, new Size(1366, 768), true);
                Run(output, "small", 1.5f, new Size(800, 600), true);
                Run(output, "narrow", 2f, new Size(800, 560), true);
                Run(output, "laptop", 1.5f, new Size(1366, 728), true);
                Run(output, "large", 2f, new Size(1920, 1080), true);
                Require(clipped == 0, "Clipped labels");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.ToString());
                return 1;
            }
        }
    }
}
#endif
