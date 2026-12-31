using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DogSC.Setup
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool fixture = args.Length > 0;
            bool interactive = !fixture;
            string destination = null;
            try
            {
                // Command-line destination and unattended runs are for the isolated
                // test fixture only. Production installs always go through the wizard.
                if (fixture)
                {
                    if (args.Length < 2 || args[0] != "--sandbox") return 2;
                    for (var i = 2; i < args.Length; i++)
                    {
                        if (args[i] == "--interactive" && !interactive) interactive = true;
                        else if (args[i] == "--destination" && destination == null && !Installer.Removing &&
                            i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                            destination = args[++i];
                        else return 2;
                    }
                }
                var installer = new Installer(fixture ? args[1] : null);
                if (installer.StartRemovalCopyIfNeeded(args)) return 0;
                using (var mutex = new Mutex(true, @"Local\DogSC.Setup." + (fixture ? Path.GetFileName(args[1]) : "Windows"), out var first))
                {
                    if (!first) throw new IOException("已有安装程序正在运行。");
                    if (!interactive)
                    {
                        if (destination != null) installer.SetDestination(destination);
                        installer.Run(true, (p, s) => { });
                    }
                    else
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        using (var body = new SetupFace("MiSans-Regular.otf", "Microsoft YaHei UI", 10))
                        using (var heading = new SetupFace("MiSans-Semibold.otf", "Microsoft YaHei UI", 18, FontStyle.Bold))
                        using (var latin = new SetupFace("Inter-Regular.ttf", "Segoe UI", 10))
                        using (var notice = new Font(body.Font.FontFamily, 9))
                        using (var wizard = new Wizard(installer, body.Font, heading.Font, latin.Font, notice, destination))
                            Application.Run(wizard);
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (fixture) Console.Error.WriteLine(ex);
                else MessageBox.Show(ex.Message, "DogSC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    // WinForms measures with GDI+ but also uses native GDI controls. Keep the
    // font bytes pinned and both registrations private to this process.
    internal sealed class SetupFace : IDisposable
    {
        [DllImport("gdi32.dll")]
        static extern IntPtr AddFontMemResourceEx(IntPtr data, uint size, IntPtr reserved, out uint count);
        [DllImport("gdi32.dll")]
        static extern bool RemoveFontMemResourceEx(IntPtr handle);

        readonly PrivateFontCollection fonts = new PrivateFontCollection();
        GCHandle bytes;
        IntPtr registration;
        public Font Font { get; private set; }

        public SetupFace(string name, string fallback, float size, FontStyle fallbackStyle = FontStyle.Regular)
        {
            try
            {
                using (var stream = typeof(SetupFace).Assembly.GetManifestResourceStream(name))
                using (var reader = new BinaryReader(stream))
                {
                    var buffer = reader.ReadBytes(checked((int)stream.Length));
                    bytes = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                    var address = bytes.AddrOfPinnedObject();
                    registration = AddFontMemResourceEx(address, (uint)buffer.Length, IntPtr.Zero, out _);
                    if (registration != IntPtr.Zero)
                    {
                        fonts.AddMemoryFont(address, buffer.Length);
                        var families = fonts.Families;
                        if (families.Length != 0) Font = new Font(families[0], size);
                    }
                }
            }
            catch (ArgumentException) { } // Some managed PCs block private fonts.
            catch (ExternalException) { }
            if (Font == null) Font = new Font(fallback, size, fallbackStyle);
        }

        public void Dispose()
        {
            Font.Dispose();
            fonts.Dispose();
            if (registration != IntPtr.Zero) RemoveFontMemResourceEx(registration);
            if (bytes.IsAllocated) bytes.Free();
        }
    }

    internal sealed class Wizard : Form
    {
        readonly Color blue = Color.FromArgb(0x15, 0x5f, 0xc5);
        readonly Color muted = Color.FromArgb(82, 101, 128);
        readonly Color outline = Color.FromArgb(190, 203, 221);
        readonly Color warning = Color.FromArgb(176, 44, 31);
        const string Ready = "继续前请先退出 DogSC。";
        readonly Installer engine;
        readonly string initialRoot;
        readonly Label heading = new Label(), detail = new Label();
        readonly Label status = new Label { Name = "StatusLabel", UseMnemonic = false };
        readonly Label locationLabel = new Label(), hint = new Label();
        readonly Panel pathFrame = new Panel();
        readonly TextBox destination = new TextBox { Name = "DestinationBox", AccessibleName = "安装位置" };
        readonly Button browse = new Button { Name = "BrowseButton" };
        readonly LinkLabel reset = new LinkLabel { Name = "ResetLink" };
        readonly Button action = new Button { Name = "ActionButton" }, cancel = new Button { Name = "CancelButton" };
        readonly CheckBox desktop = new CheckBox { Name = "DesktopCheckBox" }, launch = new CheckBox { Name = "LaunchCheckBox" };
        readonly ProgressBar bar = new ProgressBar();
        bool busy, done, invalidPath;
        readonly bool remove = Installer.Removing;

        public Wizard(Installer installer, Font body, Font headingFont, Font latin, Font notice, string preset)
        {
            engine = installer;
            initialRoot = engine.Root;
            var upgrade = !remove && engine.IsUpgrade;
            var verb = remove ? "卸载" : upgrade ? "升级" : "安装";
            Name = "SetupWizard";
            Text = "DogSC " + verb + "向导";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = body;
            ForeColor = Color.FromArgb(0x17, 0x28, 0x42);
            BackColor = Color.White;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            int footer = remove ? 300 : 348;
            ClientSize = new Size(600, footer + 78);
            void Put(Control child, int x, int y, int w, int h)
            {
                child.SetBounds(x, y, w, h);
                Controls.Add(child);
            }
            Put(new Panel { BackColor = blue }, 0, 0, 600, 5);
            Put(new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom }, 35, 28, 58, 58);
            heading.Font = headingFont;
            heading.Text = verb + " DogSC";
            Put(heading, 111, 22, 450, 40);
            Put(new Label { Text = "Windows  ·  x64     /     " + Build.Version, Font = latin, ForeColor = blue }, 114, 63, 440, 28);
            detail.Text = remove ? "仅移除应用和快捷方式。你的录屏、工程和设置都会保留。" :
                upgrade ? "可以保留原安装位置或更换目录。你的录屏、工程和设置都会保留。" :
                "仅为当前用户安装，并在开始菜单中添加 DogSC。";
            Put(detail, 35, 102, 530, 30);

            locationLabel.Text = remove ? "当前安装位置" : "安装位置";
            locationLabel.TextAlign = ContentAlignment.MiddleLeft;
            Put(locationLabel, 35, 138, 315, 28);
            reset.Text = upgrade ? "恢复原位置" : "恢复推荐位置";
            reset.LinkColor = reset.ActiveLinkColor = reset.VisitedLinkColor = blue;
            reset.LinkBehavior = LinkBehavior.HoverUnderline;
            reset.TextAlign = ContentAlignment.MiddleRight;
            reset.LinkClicked += (_, _) => ShowPath(initialRoot);
            reset.TabIndex = 2;
            if (!remove) Put(reset, 399, 138, 166, 28);

            pathFrame.Name = "DestinationFrame";
            pathFrame.BackColor = outline;
            pathFrame.Padding = new Padding(1);
            pathFrame.TabIndex = 0;
            var field = new Panel { Dock = DockStyle.Fill, BackColor = remove ? Color.FromArgb(243, 247, 253) : Color.White };
            destination.BorderStyle = BorderStyle.None;
            destination.ReadOnly = remove;
            destination.BackColor = field.BackColor;
            destination.ForeColor = ForeColor;
            destination.Text = remove ? initialRoot : preset ?? initialRoot;
            destination.GotFocus += (_, _) => OutlinePath();
            destination.LostFocus += (_, _) => OutlinePath();
            destination.TextChanged += (_, _) =>
            {
                if (busy || done || remove) return;
                if (invalidPath) ShowStatus(Ready);
                OutlinePath();
            };
            field.Controls.Add(destination);
            pathFrame.Controls.Add(field);
            Put(pathFrame, 37, 172, remove ? 526 : 422, 38);
            // Keep a single-line native edit for typing, selection, and paste.
            // Let WinForms scale the padding and text with the current DPI.
            destination.SetBounds(10, 8, field.ClientSize.Width - 20, 21);
            destination.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            field.Click += (_, _) => destination.Focus();
            browse.Text = "浏览…";
            browse.TabIndex = 1;
            browse.FlatStyle = FlatStyle.Flat;
            browse.FlatAppearance.BorderColor = outline;
            browse.BackColor = Color.FromArgb(243, 247, 253);
            browse.ForeColor = blue;
            browse.Click += (_, _) => PickFolder();
            if (!remove) Put(browse, 469, 172, 94, 38);
            hint.Font = notice;
            hint.ForeColor = muted;
            hint.Text = "上方是实际安装路径，可直接修改。浏览时选父目录会自动补上 DogSC。";
            if (!remove) Put(hint, 35, 218, 530, 27);
            desktop.Text = "创建桌面快捷方式";
            desktop.Checked = !upgrade || engine.HasDesktop;
            desktop.TabIndex = 3;
            desktop.Visible = !remove;
            Put(desktop, 38, 254, 245, 30);
            launch.Text = "完成后启动 DogSC";
            launch.TabIndex = 4;
            launch.Visible = !remove;
            Put(launch, 301, 254, 262, 30);
            ShowStatus(Ready);
            Put(status, 35, footer - 51, 530, 47);
            bar.Visible = false;
            Put(bar, 37, footer - 84, 526, 12);
            Put(new Panel { BackColor = Color.FromArgb(225, 231, 241) }, 0, footer, 600, 1);
            Put(new Label { Text = "本软件使用了 MiSans 字体", Font = notice, ForeColor = muted,
                TextAlign = ContentAlignment.MiddleLeft }, 35, footer + 19, 263, 40);
            cancel.Text = "取消";
            cancel.TabIndex = 6;
            cancel.Click += (_, _) => Close();
            Put(cancel, 330, footer + 19, 101, 40);
            action.Text = verb;
            action.TabIndex = 5;
            action.BackColor = blue;
            action.ForeColor = Color.White;
            action.FlatStyle = FlatStyle.Flat;
            action.FlatAppearance.BorderSize = 0;
            action.Click += (_, _) => Run();
            Put(action, 443, footer + 19, 120, 40);
            if (!remove) AcceptButton = action;
            CancelButton = cancel;
            FormClosing += (_, e) => e.Cancel = busy;
        }

        void OutlinePath()
        {
            pathFrame.BackColor = invalidPath ? warning :
                destination.Focused && !destination.ReadOnly ? blue : outline;
        }

        void ShowStatus(string message, bool pathError = false)
        {
            status.Text = message;
            status.ForeColor = pathError ? warning : muted;
            invalidPath = pathError;
            OutlinePath();
        }

        void ShowPath(string path)
        {
            destination.Text = path;
            destination.Focus();
            destination.Select(path.Length, 0);
            destination.ScrollToCaret();
        }

        void PickFolder()
        {
            if (busy || done || remove) return;
            using (var picker = new FolderBrowserDialog
            {
                Description = "选择安装的父目录，或直接选择 DogSC 文件夹。",
                ShowNewFolderButton = true
            })
            {
                var current = destination.Text;
                if (Directory.Exists(current)) picker.SelectedPath = current;
                else
                {
                    try
                    {
                        var parent = Path.GetDirectoryName(current);
                        if (Directory.Exists(parent)) picker.SelectedPath = parent;
                    }
                    catch (ArgumentException) { } // Browsing can fix incomplete typed paths.
                    catch (PathTooLongException) { }
                }
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                var selected = picker.SelectedPath;
                var leaf = Path.GetFileName(selected.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                ShowPath(string.Equals(leaf, "DogSC", StringComparison.OrdinalIgnoreCase) ?
                    selected : Path.Combine(selected, "DogSC"));
            }
        }

        void SetWorking(bool working)
        {
            busy = working;
            action.Enabled = cancel.Enabled = !working;
            destination.ReadOnly = remove || working;
            reset.Enabled = browse.Enabled = desktop.Visible = launch.Visible = !working && !remove;
            bar.Value = 0;
            bar.Visible = working;
            OutlinePath();
        }

        void Run()
        {
            if (busy) return;
            if (done)
            {
                if (!remove && launch.Checked)
                {
                    try { Process.Start(new ProcessStartInfo(engine.App) { WorkingDirectory = engine.Root }); }
                    catch (Exception e) { MessageBox.Show(e.Message, "DogSC"); }
                }
                Close();
                return;
            }
            if (!remove)
            {
                // Only browsing appends a leaf. Typed paths are exact, and validation
                // is shared with the unattended installer and performed on submit.
                try { engine.SetDestination(destination.Text); }
                catch (Exception error)
                {
                    ShowStatus(error.Message, true);
                    destination.Focus();
                    destination.SelectAll();
                    return;
                }
                destination.Text = engine.Root;
            }
            var shortcut = desktop.Checked;
            SetWorking(true);
            ShowStatus(remove ? "正在准备卸载…" : "正在检查安装位置…");
            var worker = new Thread(() =>
            {
                try
                {
                    engine.Run(shortcut, (n, msg) => BeginInvoke(new Action(() =>
                    {
                        bar.Value = n;
                        status.Text = msg;
                    })));
                    BeginInvoke(new Action(() =>
                    {
                        done = action.Enabled = true;
                        busy = cancel.Visible = false;
                        if (!remove)
                        {
                            reset.Visible = browse.Visible = hint.Visible = false;
                            pathFrame.Width = browse.Right - pathFrame.Left;
                            locationLabel.Text = "已安装到";
                        }
                        heading.Text = remove ? "已卸载 DogSC" : "DogSC 已准备就绪";
                        detail.Text = remove ? "录制工程和个人设置已保留。" : "现在可以录屏、剪辑并导出视频了。";
                        action.Text = "完成";
                    }));
                }
                catch (Exception error)
                {
                    BeginInvoke(new Action(() =>
                    {
                        SetWorking(false);
                        ShowStatus("操作未完成，请检查后重试。");
                        MessageBox.Show(this, error.Message, "DogSC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }));
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
    }
}
