using System.Runtime.InteropServices;

namespace DogSC;

/// <summary>
/// Ask the Windows Shell for a path without first creating the destination.
/// Both WinRT save pickers can leave an empty file if encoding is cancelled.
/// </summary>
internal static class EditorSaveDialog
{
    private const uint OverwritePrompt = 0x2, NoChangeDir = 0x8, ForceFileSystem = 0x40,
        PathMustExist = 0x800, NoTestFileCreate = 0x10000;
    private const int Cancelled = unchecked((int)0x800704C7);
    private const uint FileSystemPath = 0x80058000;

    public static string? Choose(nint owner, string directory, string name, bool srt = false)
    {
        var type = Type.GetTypeFromCLSID(new Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B"), true)!;
        var dialog = (IFileDialog)Activator.CreateInstance(type)!;
        IShellItem? folder = null, file = null;
        try
        {
            dialog.GetOptions(out var options);
            dialog.SetOptions(options | OverwritePrompt | NoChangeDir | ForceFileSystem | PathMustExist | NoTestFileCreate);
            dialog.SetFileTypes(1, [srt ? new FileType { Label = "SRT 字幕", Pattern = "*.srt" }
                : new FileType { Label = "MP4 视频", Pattern = "*.mp4" }]);
            dialog.SetDefaultExtension(srt ? "srt" : "mp4");
            dialog.SetFileName(name);
            var iid = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(directory, 0, ref iid, out folder);
            dialog.SetFolder(folder);
            var hr = dialog.Show(owner);
            if (hr == Cancelled) return null;
            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResult(out file);
            file.GetDisplayName(FileSystemPath, out var path);
            return path;
        }
        finally
        {
            if (file != null) Marshal.ReleaseComObject(file);
            if (folder != null) Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(dialog);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out IShellItem result);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileType { public string Label, Pattern; }

    // Methods preceding GetDisplayName and SetDefaultExtension must keep their
    // original COM vtable slots. Unused methods are never invoked.
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(nint owner);
        void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] FileType[] filters);
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder();
        void SetFolder(IShellItem item);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName();
        void SetTitle();
        void SetOkButtonLabel();
        void SetFileNameLabel();
        void GetResult(out IShellItem file);
        void AddPlace();
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
    }
}
