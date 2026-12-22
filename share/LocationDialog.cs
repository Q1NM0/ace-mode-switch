using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace LocalAceSetup
{
    internal sealed class LocationDialog : Form
    {
        private const string ProgramFolder = @"Program Files\Local ACE Mode Switch";
        private const string DataFolder = "Local ACE Mode Switch Data";
        private static readonly Color Ink = Color.FromArgb(23, 45, 60);
        private static readonly Color Muted = Color.FromArgb(83, 104, 121);
        private static readonly Color Accent = Color.FromArgb(0, 121, 111);
        private static readonly Color Line = Color.FromArgb(216, 226, 232);
        private static readonly Color Surface = Color.FromArgb(244, 247, 249);
        private static readonly Color Pale = Color.FromArgb(225, 246, 241);
        private readonly Dictionary<string, string> space = new Dictionary<string, string>();
        private readonly float density;
        private readonly bool compact;
        private readonly bool upgrade;
        private readonly TextBox programBox, dataBox;
        private readonly CheckBox desktop;
        private readonly ToolTip fullPaths = new ToolTip { AutoPopDelay = 15000 };
        private readonly string initialProgram, initialData;
        private readonly Font heading, title, caption, action;
        internal string ProgramPath, DataPath;
        internal bool DesktopShortcut;

        private static float ScreenScale()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        internal LocationDialog(string program, string data, bool upgrading)
            : this(program, data, upgrading, ScreenScale(), SystemInformation.WorkingArea.Size) { }

        internal LocationDialog(string program, string data, bool upgrading, float scale, Size screen)
        {
            upgrade = upgrading;
            density = Math.Max(1f, Math.Min(scale, Math.Min(screen.Width / 522f, screen.Height / 380f)));
            compact = screen.Height < U(590);
            string root = Path.GetPathRoot(Environment.SystemDirectory);
            initialProgram = ProgramPath = String.IsNullOrWhiteSpace(program) ? root + ProgramFolder : program;
            initialData = DataPath = String.IsNullOrWhiteSpace(data) ? root + DataFolder : data;
            ReadDrives();

            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowIcon = MinimizeBox = MaximizeBox = false;
            Text = upgrading ? "ACE 模式切换 · 升级" : "ACE 模式切换 · 安装";
            Font = Face(14, false);
            heading = Face(21, true);
            title = Face(16, true);
            caption = Face(13, false);
            action = Face(14, true);
            BackColor = Surface;
            ForeColor = Ink;
            int headerHeight = U(compact ? 68 : 86);
            int footerHeight = U(compact ? 58 : 70);
            int bodyHeight = U(compact ? 320 : 382);
            ClientSize = new Size(Math.Min(U(666), screen.Width - U(24)),
                Math.Min(headerHeight + footerHeight + bodyHeight, screen.Height - U(52)));

            int width = ClientSize.Width, height = ClientSize.Height;
            Panel layout = Area(this, "Layout", 0, 0, width, height, Surface);
            Panel header = Area(layout, "Header", 0, 0, width, headerHeight, Color.White);
            header.Paint += PaintHeader;
            int offset = U(compact ? 9 : 0);
            LabelAt(header, "ACE 模式切换  4.27", U(78), U(11) - offset, width - U(94), U(35), heading, Ink);
            LabelAt(header, "开始前预检空间、权限、临时目录和旧版安装。", U(79), U(46) - offset, width - U(92), U(24), Font, Muted).Name = "Preflight";
            if (width >= U(530))
            {
                Panel tag = Area(header, "Edition", width - U(110), U(27) - offset, U(86), U(30), Color.White);
                tag.Paint += delegate(object sender, PaintEventArgs e)
                {
                    Box(e.Graphics, tag.ClientRectangle, U(15), Pale, Pale, 1);
                    TextRenderer.DrawText(e.Graphics, upgrading ? "版本升级" : "首次安装", action,
                        tag.ClientRectangle, Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                };
            }

            Panel main = Area(layout, "Choices", 0, headerHeight, width, height - headerHeight - footerHeight, Surface);
            main.AutoScroll = true;
            int contentWidth = Math.Max(U(466), width - (main.Height < bodyHeight ? SystemInformation.VerticalScrollBarWidth : 0));
            main.AutoScrollMinSize = new Size(contentWidth, bodyHeight);
            programBox = AddLocation(main, contentWidth, compact ? 8 : 16, "Program", "程序安装位置",
                "主程序和登录助手", initialProgram, ProgramFolder);
            dataBox = AddLocation(main, contentWidth, compact ? 122 : 149, "Data", "数据存放位置",
                "操作历史、加密备份、自动更新偏好和更新包缓存", initialData, DataFolder);
            int shortcuts = U(compact ? 232 : 279);
            desktop = new CheckBox { Name = "DesktopShortcut", Text = "桌面快捷方式", Checked = !upgrading,
                TabIndex = main.Controls.Count, UseVisualStyleBackColor = true };
            desktop.SetBounds(U(25), shortcuts, U(153), U(26));
            main.Controls.Add(desktop);
            CheckBox menu = new CheckBox { Name = "MenuShortcut", Text = "开始菜单快捷方式（必选）",
                Checked = true, Enabled = false, TabStop = false, UseVisualStyleBackColor = true };
            menu.SetBounds(U(192), shortcuts, U(222), U(26));
            main.Controls.Add(menu);
            LabelAt(main, "可选原目录、空目录或新目录。请核对自动补全的路径。",
                U(24), U(compact ? 260 : 311), contentWidth - U(48), U(24), caption, Muted);
            LabelAt(main, upgrading
                ? "升级保留设置。Windows 可能请求授权，完成后可选择打开软件。"
                : "Windows 可能请求授权，安装完成后可选择打开软件。",
                U(24), U(compact ? 285 : 339), contentWidth - U(48), U(24), caption, Accent).Name = "NextSteps";

            Panel footer = Area(layout, "Actions", 0, height - footerHeight, width, footerHeight, Color.White);
            footer.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen p = new Pen(Line)) e.Graphics.DrawLine(p, 0, 0, width, 0);
            };
            int buttonY = (footerHeight - U(38)) / 2;
            Button reset = AddButton(footer, "Reset", "还原初始位置", U(20), buttonY, U(122), false);
            reset.Click += delegate { programBox.Text = initialProgram; dataBox.Text = initialData; };
            Button cancel = AddButton(footer, "Cancel", "取消", width - U(232), buttonY, U(84), false);
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            Button confirm = AddButton(footer, "Confirm", upgrading ? "开始升级" : "开始安装",
                width - U(136), buttonY, U(112), true);
            confirm.Click += ConfirmLocations;
            AcceptButton = confirm;
        }

        internal static bool DesktopRequested(string request, bool upgrading, bool registered)
        {
            // An absent registration on an existing installation means the user opted out.
            if (!String.IsNullOrEmpty(request)) return request == "1";
            return !upgrading || registered;
        }

        internal void ConfigureDesktop(bool enabled, bool selected)
        {
            desktop.Enabled = enabled;
            desktop.Checked = enabled && selected;
            desktop.Text = enabled ? "桌面快捷方式" : "桌面已有同名项目";
        }

        private void ConfirmLocations(object sender, EventArgs args)
        {
            string program = programBox.Text.Trim();
            string data = dataBox.Text.Trim();
            try
            {
                string notes = InstallPreflight.Check(program,data,upgrade);
                if (!String.IsNullOrEmpty(notes) && MessageBox.Show(this,notes + "\r\n\r\n仍要继续吗？",
                    "安装预检 · 请核对",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "安装预检 · 请检查", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ProgramPath = program;
            DataPath = data;
            DesktopShortcut = desktop.Checked;
            DialogResult = DialogResult.OK;
        }

        private void ReadDrives()
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || !String.Equals(d.DriveFormat,"NTFS",StringComparison.OrdinalIgnoreCase)) continue;
                    string letter = d.Name.Substring(0, 2).ToUpperInvariant();
                    space[letter] = "";
                    double gb = d.AvailableFreeSpace / 1073741824d;
                    space[letter] = letter + "  可用 " + (gb >= 1024 ? (gb / 1024).ToString("0.##") + " TB"
                        : gb >= 1 ? gb.ToString("0.#") + " GB" : (gb * 1024).ToString("0") + " MB");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private TextBox AddLocation(Control parent, int availableWidth, int top, string key, string name,
            string help, string current, string fallback)
        {
            int w = availableWidth - U(40);
            Panel card = Area(parent, key + "Card", U(20), U(top), w, U(compact ? 105 : 121), Surface);
            card.Paint += delegate(object sender, PaintEventArgs e)
            {
                Box(e.Graphics, card.ClientRectangle, U(10), Color.White, Line, 1);
            };
            int titleY = U(compact ? 4 : 11);
            LabelAt(card, name, U(17), titleY, U(148), U(25), title, Ink);
            Label free = LabelAt(card, "", U(173), titleY, w - U(190), U(24), caption, Accent);
            free.TextAlign = ContentAlignment.MiddleRight;
            free.Name = key + "Space";
            LabelAt(card, help, U(17), titleY + U(25), w - U(34), U(21), caption, Muted);

            ComboBox drive = new ComboBox { Name = key + "Drive", AccessibleName = name + "盘符",
                FlatStyle = FlatStyle.Flat, DropDownStyle = ComboBoxStyle.DropDownList, ForeColor = Ink };
            foreach (string item in space.Keys) drive.Items.Add(item);
            int inputY = U(compact ? 58 : 66);
            Input(card, drive, U(18), inputY, U(74), U(6));
            TextBox path = new TextBox { Name = key + "Path", AccessibleName = name,
                BorderStyle = BorderStyle.None, ForeColor = Ink };
            Input(card, path, U(102), inputY, w - U(210), U(10));
            Button browse = AddButton(card, "Browse" + key, "浏览…", w - U(98), inputY, U(80), false);
            browse.AccessibleName = "浏览" + name;

            bool editing = false;
            path.TextChanged += delegate
            {
                string value = path.Text.TrimStart();
                fullPaths.SetToolTip(path, value);
                string prefix = HasRoot(value) ? value.Substring(0, 2).ToUpperInvariant() : "";
                editing = true;
                drive.SelectedIndex = drive.Items.IndexOf(prefix);
                editing = false;
                free.Text = space.ContainsKey(prefix) ? space[prefix] : "";
            };
            drive.SelectedIndexChanged += delegate
            {
                if (editing || drive.SelectedIndex < 0) return;
                string value = path.Text.TrimStart();
                path.Text = (string)drive.SelectedItem + (HasRoot(value) ? value.Substring(2) : @"\" + fallback);
            };
            browse.Click += delegate
            {
                using (FolderBrowserDialog folder = new FolderBrowserDialog())
                {
                    folder.Description = "请选择磁盘或父文件夹。向导会补齐目录名，请核对" + name + "。";
                    folder.ShowNewFolderButton = false;
                    string value = path.Text.Trim();
                    if (HasRoot(value) && drive.SelectedIndex >= 0)
                        folder.SelectedPath = Directory.Exists(value) ? value : value.Substring(0, 3);
                    if (folder.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        path.Text = TargetForSelection(folder.SelectedPath, current, key == "Program");
                        path.Focus();
                        path.SelectionStart = path.TextLength;
                        path.ScrollToCaret();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.Message, "请检查所选位置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            };
            path.Text = current;
            return path;
        }

        internal static string TargetForSelection(string selected, string original, bool program)
        {
            if (String.IsNullOrEmpty(selected) || !HasRoot(selected))
                throw new IOException("请选择本机固定磁盘或文件夹。");
            string parent = selected.Replace('/', '\\').TrimEnd('\\');
            string folder = program ? ProgramFolder : DataFolder;
            if (parent.Length == 2) return Path.Combine(parent + @"\", folder);
            string name = Path.GetFileName(folder);
            if (String.Equals(parent, (original ?? "").Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                || String.Equals(Path.GetFileName(parent), name, StringComparison.OrdinalIgnoreCase))
                return parent;
            return Path.Combine(parent, name);
        }

        private static bool HasRoot(string value)
        {
            return value.Length >= 3 && value[1] == ':' && (value[2] == '\\' || value[2] == '/');
        }

        private void Input(Panel card, Control input, int x, int y, int width, int inset)
        {
            Panel field = Area(card, input.Name + "Field", x, y, width, U(38), Color.White);
            field.Paint += delegate(object sender, PaintEventArgs e)
            {
                Box(e.Graphics, field.ClientRectangle, U(6), Color.White,
                    input.Focused ? Accent : Color.FromArgb(186, 203, 211), input.Focused ? U(2) : 1);
            };
            field.Controls.Add(input);
            input.Width = width - 2 * inset;
            input.Location = new Point(inset, (field.Height - input.Height) / 2);
            input.GotFocus += delegate { field.Invalidate(); };
            input.LostFocus += delegate { field.Invalidate(); };
            field.Click += delegate { input.Focus(); };
        }

        private Button AddButton(Control parent, string name, string text, int x, int y, int width, bool primary)
        {
            Button b = new ChoiceButton(primary, U(6)) { Name = name, Text = text,
                Font = primary ? action : Font, TabIndex = parent.Controls.Count };
            b.SetBounds(x, y, width, U(38));
            parent.Controls.Add(b);
            return b;
        }

        private static Panel Area(Control parent, string name, int x, int y, int w, int h, Color color)
        {
            Panel panel = new Panel { Name = name, BackColor = color, TabIndex = parent.Controls.Count };
            panel.SetBounds(x, y, w, h);
            parent.Controls.Add(panel);
            return panel;
        }

        private static Label LabelAt(Control parent, string text, int x, int y, int w, int h, Font font, Color color)
        {
            Label label = new Label { Text = text, UseMnemonic = false, Font = font,
                ForeColor = color, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft };
            label.SetBounds(x, y, w, h);
            parent.Controls.Add(label);
            return label;
        }

        private int U(int units) { return (int)Math.Round(units * density); }
        private Font Face(int pixels, bool bold)
        {
            return new Font("Microsoft YaHei UI", U(pixels), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private void PaintHeader(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (Pen p = new Pen(Line)) g.DrawLine(p, 0, ((Panel)sender).Height - 1, ClientSize.Width, ((Panel)sender).Height - 1);
            if (compact) g.TranslateTransform(0, -U(9));
            Box(g, new Rectangle(U(24), U(22), U(42), U(42)), U(11), Accent, Accent, 1);
            using (Pen p = new Pen(Color.FromArgb(158, 227, 215), U(3)))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                g.DrawLine(p, U(34), U(38), U(56), U(38));
                g.DrawLine(p, U(34), U(48), U(56), U(48));
            }
            g.FillEllipse(Brushes.White, U(46), U(34), U(8), U(8));
            g.FillEllipse(Brushes.White, U(36), U(44), U(8), U(8));
            g.ResetTransform();
        }

        private static void Box(Graphics g, Rectangle bounds, int r, Color fill, Color stroke, int thickness)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = r * 2;
            float left = bounds.Left + thickness * .5f, right = bounds.Right - thickness * .5f - d;
            float top = bounds.Top + thickness * .5f, bottom = bounds.Bottom - thickness * .5f - d;
            using (GraphicsPath outline = new GraphicsPath())
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(stroke, thickness))
            {
                outline.AddArc(left, top, d, d, 180, 90);
                outline.AddArc(right, top, d, d, 270, 90);
                outline.AddArc(right, bottom, d, d, 0, 90);
                outline.AddArc(left, bottom, d, d, 90, 90);
                outline.CloseFigure();
                g.FillPath(brush, outline);
                g.DrawPath(pen, outline);
            }
        }

        private sealed class ChoiceButton : Button
        {
            private readonly bool primary;
            private readonly int radius;
            internal ChoiceButton(bool main, int r)
            {
                primary = main;
                radius = r;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                BackColor = Color.White;
                Cursor = Cursors.Hand;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                bool over = ClientRectangle.Contains(PointToClient(Cursor.Position));
                Color fill = primary ? (over ? Color.FromArgb(0, 99, 92) : Accent) : (over ? Pale : Color.White);
                Box(e.Graphics, ClientRectangle, radius, fill, primary ? fill : (Focused || over ? Accent : Line), 1);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, primary ? Color.White : Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4),
                        primary ? Color.White : Accent, fill);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                heading.Dispose();
                title.Dispose();
                caption.Dispose();
                action.Dispose();
                fullPaths.Dispose();
            }
        }
    }
}
