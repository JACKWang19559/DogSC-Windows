using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DogSC.Core;

internal static class ProjectFiles
{
    // A document names a sibling MP4, never a URL, device, network share or alternate data stream.
    public static string ProjectPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!PlainName(Path.GetFileName(full), ".json") ||
            (OperatingSystem.IsWindows() && (full.StartsWith(@"\\", StringComparison.Ordinal) ||
                full.AsSpan(2).Contains(':') || new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network)))
            throw new InvalidDataException("请选择本地工程目录中的 JSON 文件。");
        RejectLink(Path.GetDirectoryName(full)!);
        RejectLink(full);
        return full;
    }

    public static string VideoPath(string projectFile, string name)
    {
        if (!PlainName(name, ".mp4")) throw new InvalidDataException("工程中的原片路径无效。");
        var full = Path.Combine(Path.GetDirectoryName(projectFile)!, name);
        RejectLink(full);
        return full;
    }

    private static bool PlainName(string name, string extension) =>
        !string.IsNullOrWhiteSpace(name) && name.Length > extension.Length &&
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny([':', '/', '\\']) < 0;

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("工程目录和文件不能使用链接，请复制实际文件后打开。");
        }
        catch (FileNotFoundException) { } // A new project or export has no file yet.
        catch (DirectoryNotFoundException) { }
    }

    public static void CheckOutput(Project project, string output)
    {
        const string conflict = "请换一个导出文件名，以免覆盖原片或工程文件。";
        if (project.SourceFiles.Contains(output, StringComparer.OrdinalIgnoreCase) ||
            output.Equals(project.ProjectFile, StringComparison.OrdinalIgnoreCase)) throw new IOException(conflict);
        if (!PlainName(Path.GetFileName(output), ".mp4")) throw new IOException("请使用 MP4 文件名导出。");
        RejectLink(output);
        if (!OperatingSystem.IsWindows() || !File.Exists(output)) return;
        // Drive aliases, short paths and hard links can have different strings but identify one file.
        var id = Identity(output);
        if (project.SourceFiles.Any(path => File.Exists(path) && id == Identity(path)) ||
            (File.Exists(project.ProjectFile) && id == Identity(project.ProjectFile))) throw new IOException(conflict);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        public ulong Volume;
        public Guid Id;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
        out FileId info, uint size);

    private static (ulong, Guid) Identity(string path)
    {
        const int fileIdInfo = 18;
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandleEx(file, fileIdInfo, out var info, (uint)Marshal.SizeOf<FileId>()))
            throw new IOException("无法确认导出位置是否会覆盖原片。", new Win32Exception(Marshal.GetLastWin32Error()));
        return (info.Volume, info.Id);
    }
}
