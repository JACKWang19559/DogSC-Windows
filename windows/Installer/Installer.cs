using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace DogSC.Setup
{
    internal sealed class Installer
    {
        const string Product = "DogSC Windows setup v1";
        const string Uninstaller = "Uninstall.exe";
        const string Manifest = "DogSC.install";
        const string RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DogSC.Windows";
        static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        static readonly Assembly Self = Assembly.GetExecutingAssembly();
        readonly string sandbox, menu, desktop, temp;
        readonly Stack<Action> undo = new Stack<Action>();
        public readonly string Root;
        public bool IsUpgrade => File.Exists(Path.Combine(Root, Manifest));
        public bool HasDesktop => File.Exists(desktop);
        public string App => Path.Combine(Root, "DogSC.exe");
        public static readonly bool Removing = Self.GetManifestResourceInfo("DogSC.zip") == null;

        public Installer(string fixture)
        {
            if (fixture != null)
            {
                sandbox = Path.GetFullPath(fixture).TrimEnd('\\');
                var id = Path.GetFileName(sandbox);
                if (!Guid.TryParseExact(id, "N", out _) || !sandbox.EndsWith(@"\Tests\" + id, StringComparison.OrdinalIgnoreCase)
                    || File.ReadAllText(Path.Combine(sandbox, ".dogsc-fixture")).Trim() != id)
                    throw new InvalidDataException("测试目录无效。");
                RejectLink(sandbox);
            }
            string Folder(Environment.SpecialFolder folder) => sandbox != null ? Path.Combine(sandbox, folder.ToString()) :
                Environment.GetFolderPath(folder);
            var data = Folder(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrWhiteSpace(data)) throw new IOException("找不到当前用户的本地应用目录。");
            Root = Path.Combine(data, "Programs", "DogSC");
            temp = Path.Combine(data, "Temp");
            menu = Path.Combine(Folder(Environment.SpecialFolder.Programs), "DogSC.lnk");
            desktop = Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), "DogSC.lnk");
        }

        static void RejectLink(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("请移除安装目录内的链接后重试。");
        }

        static string Inside(string parent, string relative)
        {
            var path = parent;
            foreach (var part in relative.Replace('/', '\\').Split('\\'))
            {
                if (String.IsNullOrWhiteSpace(part) || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("安装清单包含无效路径。");
                path = Path.Combine(path, part);
                RejectLink(path);
            }
            return path;
        }

        static string Hash(Stream input)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }

        static string Hash(string path)
        {
            using (var stream = File.OpenRead(path)) return Hash(stream);
        }

        static void Parent(string path) => Directory.CreateDirectory(Path.GetDirectoryName(path));

        void Move(string from, string to)
        {
            Parent(to);
            File.Move(from, to);
            undo.Push(() => { Parent(from); File.Move(to, from); });
        }

        Dictionary<string, string> Installed()
        {
            var files = new Dictionary<string, string>(Names);
            var path = Inside(Root, Manifest);
            if (!File.Exists(path))
            {
                if (Removing || Directory.EnumerateFileSystemEntries(Root).Any())
                    throw new IOException("此目录包含其他文件，请先将文件移出。安装器不会覆盖未登记的内容。");
                return files;
            }
            var lines = File.ReadAllLines(path);
            if (lines.Length < 4 || lines[0] != Product || !Version.TryParse(lines[1], out var existing))
                throw new InvalidDataException("安装清单异常，请先恢复原清单。");
            if (!Removing && existing > new Version(Build.Version))
                throw new IOException("已安装更新版本，请使用相同或更高版本的安装包。");
            foreach (var line in lines.Skip(2))
            {
                var pair = line.Split('\t');
                if (pair.Length != 2 || pair[0].Length != 64 || !pair[0].All(Uri.IsHexDigit))
                    throw new InvalidDataException("文件记录无效。");
                Inside(Root, pair[1]);
                files.Add(pair[1], pair[0]);
            }
            if (!files.ContainsKey("DogSC.exe") || !files.ContainsKey(Uninstaller))
                throw new InvalidDataException("安装清单不完整。");
            return files;
        }

        static void Extract(string fresh, Action<int, string> progress)
        {
            var files = new Dictionary<string, string>(Names);
            void Add(string relative, Stream source)
            {
                var path = Inside(fresh, relative);
                Parent(path);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) source.CopyTo(output);
                files.Add(relative, Hash(path));
            }

            using (var payload = Self.GetManifestResourceStream("DogSC.zip"))
            {
                progress(3, "检查安装包");
                if (Hash(payload) != Build.Hash) throw new InvalidDataException("安装包校验失败，请重新下载。");
                payload.Position = 0;
                using (var archive = new ZipArchive(payload, ZipArchiveMode.Read))
                {
                    int index = 0;
                    foreach (var entry in archive.Entries)
                    {
                        if (!entry.FullName.StartsWith("DogSC/", StringComparison.Ordinal))
                            throw new InvalidDataException("安装包目录不正确。");
                        if (entry.Name.Length == 0) continue;
                        using (var source = entry.Open()) Add(entry.FullName.Substring(6).Replace('/', '\\'), source);
                        if (++index % 10 == 0) progress(10 + index * 58 / archive.Entries.Count, "正在准备程序文件");
                    }
                }
            }
            if (!files.ContainsKey("DogSC.exe") || !files.ContainsKey("DogSC.dll"))
                throw new InvalidDataException("缺少应用程序。");
            using (var stub = Self.GetManifestResourceStream("Uninstall.exe")) Add(Uninstaller, stub);
            File.WriteAllLines(Inside(fresh, Manifest), new[] { Product, Build.Version }
                .Concat(files.Select(p => p.Value + "\t" + p.Key)), Encoding.UTF8);
        }

        void Shortcut(string path, bool needed)
        {
            RejectLink(path);
            if (!Path.IsPathRooted(path)) throw new IOException("无法找到快捷方式目录。");
            bool exists = File.Exists(path);
            if (!needed && !exists) return;
            Parent(path);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic link = shell.CreateShortcut(path);
            if (exists && !Names.Equals((string)link.TargetPath, App))
            {
                if (!needed) return;
                throw new IOException("已有同名快捷方式，请先改名后再试。\n" + path);
            }
            if (exists == needed) return;
            if (needed)
            {
                link.TargetPath = App;
                link.WorkingDirectory = Root;
                link.IconLocation = App + ",0";
                link.Description = "DogSC 屏幕录制与剪辑";
                undo.Push(() => File.Delete(path));
                link.Save();
            }
            else
            {
                var saved = File.ReadAllBytes(path);
                File.Delete(path);
                undo.Push(() => File.WriteAllBytes(path, saved));
            }
        }

        void Register()
        {
            var values = new Dictionary<string, object> {
                { "DisplayName", "DogSC" }, { "DisplayVersion", Build.Version }, { "DisplayIcon", App },
                { "InstallLocation", Root }, { "Publisher", "DogSC" }, { "NoModify", 1 }, { "NoRepair", 1 },
                { "UninstallString", "\"" + Path.Combine(Root, Uninstaller) + "\"" }
            };
            if (sandbox != null)
            {
                var path = Inside(sandbox, "Uninstall.txt");
                if (Removing) File.Delete(path);
                else File.WriteAllLines(path, values.Select(v => v.Key + "=" + v.Value));
                return;
            }

            Dictionary<string, object> previous = null;
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryKey))
            {
                if (key != null)
                {
                    if (!Names.Equals(key.GetValue("InstallLocation") as string, Root))
                        throw new IOException("已登记其他安装位置，原有安装将保留。");
                    previous = key.GetValueNames().ToDictionary(n => n, n => key.GetValue(n));
                }
            }
            void Write(Dictionary<string, object> items)
            {
                if (items == null) { Registry.CurrentUser.DeleteSubKey(RegistryKey, false); return; }
                using (var key = Registry.CurrentUser.CreateSubKey(RegistryKey))
                    foreach (var pair in items) key.SetValue(pair.Key, pair.Value);
            }
            undo.Push(() => Write(previous));
            Write(Removing ? null : values);
        }

        public void Run(bool shortcut, Action<int, string> progress)
        {
            RejectLink(Path.GetDirectoryName(Root));
            RejectLink(Root);
            Directory.CreateDirectory(Root);
            if (Removing && !Names.Equals(Self.Location, Path.Combine(Root, Uninstaller)))
                throw new IOException("请从原安装目录运行卸载程序。");
            var old = Installed();
            var stage = Inside(Root, ".dogsc-" + Guid.NewGuid().ToString("N"));
            var fresh = Path.Combine(stage, "new");
            var backup = Path.Combine(stage, "old");
            var parents = new HashSet<string>(Names);
            bool safeCleanup = true;
            Directory.CreateDirectory(stage);
            try
            {
                if (!Removing) Extract(fresh, progress);
                progress(72, "检查已安装的文件");
                if (File.Exists(App))
                {
                    try { using (File.Open(App, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                    catch (IOException) { throw new IOException("请退出 DogSC 后重试。"); }
                }
                foreach (var item in old)
                {
                    var path = Inside(Root, item.Key);
                    if (!File.Exists(path) || Hash(path) != item.Value) continue;
                    Move(path, Inside(backup, item.Key));
                    for (var dir = Path.GetDirectoryName(path); !Names.Equals(dir, Root); dir = Path.GetDirectoryName(dir))
                        parents.Add(dir);
                }
                if (old.Count > 0) Move(Inside(Root, Manifest), Inside(backup, Manifest));

                progress(84, Removing ? "移除程序文件" : "安装程序文件");
                if (!Removing)
                {
                    foreach (var file in Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories))
                    {
                        var dest = Inside(Root, file.Substring(fresh.Length + 1));
                        if (File.Exists(dest))
                            throw new IOException("已修改的文件将保留。请将它移至其他位置后重试。\n" + dest);
                        Move(file, dest);
                    }
                }
                progress(94, "更新快捷方式");
                Shortcut(menu, !Removing);
                Shortcut(desktop, !Removing && shortcut);
                if (Removing)
                {
                    // A mapped executable can be renamed but only deleted once this process exits.
                    var own = Inside(backup, Uninstaller);
                    if (File.Exists(own))
                    {
                        RejectLink(temp);
                        Move(own, Inside(temp, "DogSC-Uninstall-" + Guid.NewGuid().ToString("N") + ".tmp"));
                    }
                }
                Register();
                undo.Clear();
            }
            catch
            {
                safeCleanup = false;
                while (undo.Count > 0) undo.Pop()();
                safeCleanup = true;
                throw;
            }
            finally
            {
                if (safeCleanup && Names.Equals(Path.GetDirectoryName(stage), Root))
                {
                    try { Directory.Delete(stage, true); }
                    catch (IOException) { }
                }
            }
            foreach (var dir in parents.OrderByDescending(d => d.Length).Concat(new[] { Root }))
            {
                try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
                catch (IOException) { }
            }
            progress(100, "完成");
        }
    }
}
