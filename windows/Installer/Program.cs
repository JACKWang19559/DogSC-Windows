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
            try
            {
                if (fixture && (args.Length != 2 || args[0] != "--sandbox")) return 2;
                var installer = new Installer(fixture ? args[1] : null);
                using (var mutex = new Mutex(true, @"Local\DogSC.Setup." + (fixture ? Path.GetFileName(args[1]) : "Windows"), out var first))
                {
                    if (!first) throw new IOException("已有安装程序正在运行。");
                    if (fixture) installer.Run(true, (p, s) => { });
                    else
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        using (var body = new SetupFace("MiSans-Regular.otf", "Microsoft YaHei UI", 10))
                        using (var heading = new SetupFace("MiSans-Semibold.otf", "Microsoft YaHei UI", 18, FontStyle.Bold))
                        using (var latin = new SetupFace("Inter-Regular.ttf", "Segoe UI", 10))
                        using (var notice = new Font(body.Font.FontFamily, 9))
                        using (var wizard = new Wizard(installer, body.Font, heading.Font, latin.Font, notice))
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
        readonly Installer engine;
        readonly Label heading = new Label(), detail = new Label(), status = new Label();
        readonly Button action = new Button(), cancel = new Button();
        readonly CheckBox desktop = new CheckBox(), launch = new CheckBox();
        readonly ProgressBar bar = new ProgressBar();
        bool busy, done;
        readonly bool remove = Installer.Removing;

        public Wizard(Installer installer, Font body, Font headingFont, Font latin, Font notice)
        {
            engine = installer;
            var verb = remove ? "卸载" : engine.IsUpgrade ? "升级" : "安装";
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
            ClientSize = new Size(578, 388);
            void Put(Control child, int x, int y, int w, int h)
            {
                child.SetBounds(x, y, w, h);
                Controls.Add(child);
            }
            Put(new Panel { BackColor = blue }, 0, 0, 578, 5);
            Put(new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom }, 35, 36, 58, 58);
            heading.Font = headingFont;
            heading.Text = verb + " DogSC";
            Put(heading, 111, 28, 428, 40);
            Put(new Label { Text = "Windows  ·  x64     /     " + Build.Version, Font = latin, ForeColor = blue }, 114, 72, 414, 28);
            detail.Text = remove ? "仅移除应用和快捷方式。你的录屏、工程和设置都会保留。" :
                "仅为当前用户" + verb + "，并在开始菜单中添加 DogSC。";
            Put(detail, 35, 124, 514, 34);
            Put(new TextBox { ReadOnly = true, Text = engine.Root, BackColor = Color.FromArgb(243, 247, 253),
                BorderStyle = BorderStyle.FixedSingle }, 37, 164, 504, 32);
            desktop.Text = "创建桌面快捷方式";
            desktop.Checked = !engine.IsUpgrade || engine.HasDesktop;
            desktop.Visible = !remove;
            Put(desktop, 38, 215, 244, 30);
            launch.Text = "完成后启动 DogSC";
            launch.Visible = !remove;
            Put(launch, 291, 215, 251, 30);
            status.Text = "继续前请先退出 DogSC。";
            status.ForeColor = Color.FromArgb(82, 101, 128);
            Put(status, 35, 264, 511, 34);
            bar.Visible = false;
            Put(bar, 37, 226, 505, 12);
            Put(new Panel { BackColor = Color.FromArgb(225, 231, 241) }, 0, 306, 578, 1);
            Put(new Label { Text = "本软件使用了 MiSans 字体", Font = notice, ForeColor = status.ForeColor,
                TextAlign = ContentAlignment.MiddleLeft }, 35, 327, 263, 40);
            cancel.Text = "取消";
            cancel.Click += (_, _) => Close();
            Put(cancel, 308, 327, 101, 40);
            action.Text = verb;
            action.BackColor = blue;
            action.ForeColor = Color.White;
            action.FlatStyle = FlatStyle.Flat;
            action.FlatAppearance.BorderSize = 0;
            action.Click += (_, _) => Run();
            Put(action, 420, 327, 120, 40);
            if (!remove) AcceptButton = action;
            CancelButton = cancel;
            FormClosing += (_, e) => e.Cancel = busy;
        }

        void Run()
        {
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
            var shortcut = desktop.Checked;
            busy = true;
            action.Enabled = cancel.Enabled = desktop.Visible = launch.Visible = false;
            bar.Visible = true;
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
                        heading.Text = remove ? "已卸载 DogSC" : "DogSC 已准备就绪";
                        detail.Text = remove ? "录制工程和个人设置已保留。" : "现在可以录屏、剪辑并导出视频了。";
                        action.Text = "完成";
                    }));
                }
                catch (Exception error)
                {
                    BeginInvoke(new Action(() =>
                    {
                        busy = bar.Visible = false;
                        status.Text = "操作未完成。";
                        desktop.Visible = launch.Visible = !remove;
                        action.Enabled = cancel.Enabled = true;
                        MessageBox.Show(this, error.Message, "DogSC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }));
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
    }
}
