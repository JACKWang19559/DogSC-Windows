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
        readonly string original, registration;
        bool fromTemp;
        public string Root { get; private set; }
        public bool IsUpgrade { get; }
        bool Relocating => IsUpgrade && !Names.Equals(original, Root);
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
            registration = RegisteredRoot();
            original = registration ?? (Removing ? Normalize(Path.GetDirectoryName(Self.Location))
                                                : Normalize(Path.Combine(data, "Programs", "DogSC")));
            CheckLocation(original);
            Root = original;
            IsUpgrade = File.Exists(Inside(original, Manifest));
            if (Removing && !IsUpgrade) throw new IOException("找不到原安装清单。");
            temp = Path.Combine(data, "Temp");
            menu = Path.Combine(Folder(Environment.SpecialFolder.Programs), "DogSC.lnk");
            desktop = Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory), "DogSC.lnk");
        }


        string RegisteredRoot()
        {
            if (sandbox != null)
            {
                string file = Inside(sandbox, "Uninstall.txt");
                if (!File.Exists(file)) return null;
                const string prefix = "InstallLocation=";
                var line = File.ReadLines(file).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
                if (line == null) throw new InvalidDataException("找不到已登记的安装目录。");
                return Normalize(line.Substring(prefix.Length));
            }
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryKey))
                return key == null ? null : Normalize(key.GetValue("InstallLocation") as string);
        }

        string Normalize(string input)
        {
            var path = (input ?? "").Trim().Replace('/', '\\');
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\' ||
                !((path[0] >= 'a' && path[0] <= 'z') || (path[0] >= 'A' && path[0] <= 'Z')))
                throw new IOException(@"请填写完整的本机安装路径，例如 D:\应用\DogSC。");
            path = path.TrimEnd('\\');
            if (path.Length < 4) throw new IOException("请选择一个文件夹，不能直接装在磁盘根目录。");
            foreach (string part in path.Substring(3).Split('\\'))
            {
                if (String.IsNullOrWhiteSpace(part) || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    System.Text.RegularExpressions.Regex.IsMatch(part, @"^(CON|PRN|NUL|AUX|LPT[1-9]|COM[1-9])(\.|$)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    throw new IOException("目录名称无效，请使用“浏览”选择其他位置。");
            }
            path = Path.GetFullPath(path);
            if (sandbox != null && !IsBelow(path, sandbox))
            {
                // A two-volume test uses a second, explicitly marked fixture in
                // TEMP. Never let a test write to a regular install directory.
                var id = Path.GetFileName(sandbox);
                var peer = Path.Combine(Path.GetTempPath(), "DogSC.Setup", "Tests", id);
                if (!IsBelow(path, peer) || Names.Equals(Path.GetPathRoot(peer), Path.GetPathRoot(sandbox)) ||
                    !File.Exists(Inside(peer, ".dogsc-fixture")) ||
                    File.ReadAllText(Inside(peer, ".dogsc-fixture")).Trim() != id)
                    throw new IOException("安装路径超出测试目录。");
            }
            return path;
        }

        static bool IsBelow(string path, string parent) =>
            path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);

        static void CheckLocation(string path)
        {
            for (var dir = path; dir != null; dir = Path.GetDirectoryName(dir))
            {
                RejectLink(dir);
                if (File.Exists(dir)) throw new IOException("路径中有同名文件，请选择其他文件夹。");
            }
        }

        public void SetDestination(string input)
        {
            if (Removing) throw new InvalidOperationException("卸载时不能更改安装目录。");
            string path = Normalize(input);
            CheckLocation(path);
            if (IsUpgrade && (IsBelow(path, original) || IsBelow(original, path)))
                throw new IOException("新旧安装目录不能互相包含，请另选一个文件夹。");
            if ((!IsUpgrade || !Names.Equals(path, original)) && Directory.Exists(path) &&
                Directory.EnumerateFileSystemEntries(path).Any())
                throw new IOException("所选文件夹已有其他内容。请新建或选择一个空文件夹。");
            Root = path;
        }

        // Windows keeps the running uninstaller mapped. When the user installs on
        // another drive, run an identical copy in the per-user temp directory so
        // all managed files can be removed on their own volume.
        public bool StartRemovalCopyIfNeeded(string[] args)
        {
            if (!Removing || Names.Equals(Path.GetPathRoot(original), Path.GetPathRoot(temp))) return false;
            string source = Inside(original, Uninstaller);
            if (!Names.Equals(Self.Location, source))
            {
                string predecessor = Environment.GetEnvironmentVariable("DOGSC_UNINSTALL_PARENT");
                if (!Names.Equals(Path.GetDirectoryName(Self.Location), temp) ||
                    !Int32.TryParse(predecessor, out var pid) ||
                    !Names.Equals(Hash(Self.Location), Hash(source)))
                    throw new IOException("请从原安装目录运行卸载程序。");
                try
                {
                    using (var parent = Process.GetProcessById(pid))
                        if (!parent.WaitForExit(10000)) throw new IOException("退出安装程序后请重试。");
                }
                catch (ArgumentException) { } // The launching process already exited.
                fromTemp = true;
                return false;
            }
            CheckLocation(temp);
            Directory.CreateDirectory(temp);
            var copy = Inside(temp, "DogSC-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(source, copy);
            var launch = new ProcessStartInfo(copy, String.Join(" ", args.Select(s => "\"" + s + "\""))) {
                UseShellExecute = false, WorkingDirectory = temp, CreateNoWindow = sandbox != null };
            launch.EnvironmentVariables["DOGSC_UNINSTALL_PARENT"] = Process.GetCurrentProcess().Id.ToString();
            using (Process.Start(launch)) { }
            return true;
        }

        static void RejectLink(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("安装目录不能包含符号链接或目录联接，请选择其他位置。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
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

        Dictionary<string, string> Installed(string folder)
        {
            var files = new Dictionary<string, string>(Names);
            var path = Inside(folder, Manifest);
            if (!File.Exists(path))
            {
                if (IsUpgrade || Removing || Directory.EnumerateFileSystemEntries(folder).Any())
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
                Inside(folder, pair[1]);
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
            var previousApp = Path.Combine(original, "DogSC.exe");
            bool owned = exists && (Names.Equals((string)link.TargetPath, previousApp) ||
                                    Names.Equals((string)link.TargetPath, App));
            if (exists && !owned)
            {
                if (!needed) return;
                throw new IOException("已有同名快捷方式，请先改名后再试。\n" + path);
            }
            if (exists && needed && Names.Equals((string)link.TargetPath, App)) return;
            var saved = exists ? File.ReadAllBytes(path) : null;
            undo.Push(() => { if (saved == null) File.Delete(path); else File.WriteAllBytes(path, saved); });
            if (!needed) { File.Delete(path); return; }
            link.TargetPath = App;
            link.WorkingDirectory = Root;
            link.IconLocation = App + ",0";
            link.Description = "DogSC 屏幕录制与剪辑";
            link.Save();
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
                byte[] saved = File.Exists(path) ? File.ReadAllBytes(path) : null;
                undo.Push(() => { if (saved == null) File.Delete(path); else File.WriteAllBytes(path, saved); });
                if (Removing) File.Delete(path);
                else File.WriteAllLines(path, values.Select(v => v.Key + "=" + v.Value));
                return;
            }

            Dictionary<string, object> previous = null;
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryKey))
            {
                if (key != null)
                {
                    if (!Names.Equals(Normalize(key.GetValue("InstallLocation") as string), registration))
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

        static void CleanupStage(string path, string parent)
        {
            if (!Names.Equals(Path.GetDirectoryName(path), parent) ||
                !Path.GetFileName(path).StartsWith(".dogsc-", StringComparison.Ordinal)) return;
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void RemoveEmptyFolders(IEnumerable<string> folders)
        {
            foreach (var dir in folders.OrderByDescending(d => d.Length))
            {
                try
                {
                    CheckLocation(dir);
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public void Run(bool shortcut, Action<int, string> progress)
        {
            if (!Names.Equals(RegisteredRoot(), registration))
                throw new IOException("安装位置已经变更，请重新打开安装程序。");
            if (!Removing) SetDestination(Root);
            CheckLocation(original);
            if (Removing && !fromTemp && !Names.Equals(Self.Location, Inside(original, Uninstaller)))
                throw new IOException("请从原安装目录运行卸载程序。");
            var existingRoot = IsUpgrade ? original : Root;
            if (!Removing && IsUpgrade && !File.Exists(Inside(original, Manifest)))
                throw new IOException("原安装清单已变更，请重新打开安装程序。");
            if (IsUpgrade && File.Exists(Inside(original, "DogSC.exe")))
            {
                try { using (File.Open(Inside(original, "DogSC.exe"), FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException) { throw new IOException("请退出 DogSC 后重试。"); }
            }
            Directory.CreateDirectory(Root);
            CheckLocation(Root);
            var old = Installed(existingRoot);
            var stage = Inside(Root, ".dogsc-" + Guid.NewGuid().ToString("N"));
            var fresh = Path.Combine(stage, "new");
            // Keep each move on its own volume. Until registration succeeds the
            // complete old install can be restored even if the target is on D:.
            var backup = Relocating ? Inside(original, ".dogsc-old-" + Guid.NewGuid().ToString("N"))
                                    : Path.Combine(stage, "old");
            var parents = new HashSet<string>(Names);
            var created = new HashSet<string>(Names);
            bool safeCleanup = true;
            Directory.CreateDirectory(stage);
            try
            {
                if (!Removing) Extract(fresh, progress);
                progress(72, "检查已安装的文件");
                foreach (var item in old)
                {
                    var path = Inside(existingRoot, item.Key);
                    if (!File.Exists(path) || Hash(path) != item.Value) continue;
                    Move(path, Inside(backup, item.Key));
                    for (var dir = Path.GetDirectoryName(path); !Names.Equals(dir, existingRoot); dir = Path.GetDirectoryName(dir))
                        parents.Add(dir);
                }
                if (old.Count > 0) Move(Inside(existingRoot, Manifest), Inside(backup, Manifest));

                progress(84, Removing ? "移除程序文件" : "安装程序文件");
                if (!Removing)
                {
                    foreach (var file in Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories))
                    {
                        var dest = Inside(Root, file.Substring(fresh.Length + 1));
                        if (File.Exists(dest))
                            throw new IOException("已修改的文件将保留。请将它移至其他位置后重试。\n" + dest);
                        // A failed move can leave an otherwise empty destination
                        // full of subfolders, which would block the next attempt.
                        for (var dir = Path.GetDirectoryName(dest); !Names.Equals(dir, Root) && !Directory.Exists(dir);
                             dir = Path.GetDirectoryName(dir))
                            created.Add(dir);
                        Move(file, dest);
                    }
                }
                progress(94, "更新快捷方式");
                Shortcut(menu, !Removing);
                Shortcut(desktop, !Removing && shortcut);
                if (Removing && !fromTemp)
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
                RemoveEmptyFolders(created);
                throw;
            }
            finally
            {
                if (safeCleanup)
                {
                    CleanupStage(stage, Root);
                    if (Relocating) CleanupStage(backup, original);
                }
            }
            RemoveEmptyFolders(parents.Concat(new[] { existingRoot }));
            progress(100, "完成");
        }
    }
}
