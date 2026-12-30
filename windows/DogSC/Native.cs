using System.Runtime.InteropServices;
using System.Text;
using DogSC.Capture;
using DogSC.Core;

namespace DogSC;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left,Top,Right,Bottom;
        public readonly int Width => Right-Left;
        public readonly int Height => Bottom-Top;
        public Rect(int x,int y,int w,int h) => (Left,Top,Right,Bottom)=(x,y,x+w,y+h);
        public readonly bool Contains(int x,int y) => x>=Left && y>=Top && x<Right && y<Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X,Y; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size;
        public Rect Bounds,Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Minmax { public Point Reserved,MaxSize,MaxPosition,MinTrack,MaxTrack; }
    internal record Target(nint Handle,string Name,Rect Area,Rect Work)
    {
        public override string ToString()=>Name;
    }
    internal delegate nint Subclass(nint hwnd,uint msg,nint wp,nint lp,nuint id,nuint data);
    private delegate bool MonitorProc(nint monitor,nint dc,nint rect,nint data);
    private delegate bool WindowProc(nint hwnd,nint data);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorProc callback,nint data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("user32")] static extern bool EnumWindows(WindowProc callback,nint data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd,StringBuilder text,int count);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32")] static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("user32")] static extern nint GetShellWindow();
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out int value,int bytes);
    [DllImport("dwmapi")] internal static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int bytes);
    [DllImport("user32")] internal static extern bool SetWindowDisplayAffinity(nint hwnd,uint affinity);
    [DllImport("user32")] internal static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool ShowWindow(nint hwnd,int cmd);
    [DllImport("user32")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32")] internal static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32")] internal static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("comctl32",ExactSpelling=true)] internal static extern bool SetWindowSubclass(nint hwnd,Subclass fn,nuint id,nuint data);
    [DllImport("comctl32",ExactSpelling=true)] internal static extern bool RemoveWindowSubclass(nint hwnd,Subclass fn,nuint id);
    [DllImport("comctl32",ExactSpelling=true)] internal static extern nint DefSubclassProc(nint hwnd,uint msg,nint wp,nint lp);
    internal static double Scale(nint monitor) => GetDpiForMonitor(monitor,0,out uint x,out _)==0 ? x/96d : 1;
    internal static Target Screen(nint monitor)
    {
        MonitorInfo info=new(){Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
        if(!GetMonitorInfo(monitor,ref info)) throw new InvalidOperationException("显示器已断开，请重新选择。");
        var name=(info.Flags&1)!=0?"主显示器":$"显示器 {info.Device.Replace(@"\\.\DISPLAY","")}";
        return new(monitor,$"{name}    {info.Bounds.Width} × {info.Bounds.Height}",info.Bounds,info.Work);
    }
    internal static List<Target> Screens()
    {
        List<Target> result=[];
        EnumDisplayMonitors(0,0,(h,_,_,_)=>{ result.Add(Screen(h));return true;},0);
        return result.OrderByDescending(x=>x.Name.StartsWith("主")).ToList();
    }
    internal static List<Target> Windows()
    {
        List<Target> list=[];
        EnumWindows((h,_)=>{
            GetWindowThreadProcessId(h,out uint pid);
            if(pid==Environment.ProcessId||!IsWindowVisible(h)||IsIconic(h)||h==GetShellWindow()||
               (GetWindowLongW(h,-20)&0x80)!=0 || !GetWindowRect(h,out var r) || r.Width<48 ||r.Height<48) return true;
            if(DwmGetWindowAttribute(h,14,out int cloaked,4)==0 && cloaked!=0)return true;
            var title=new StringBuilder(1024);
            if(GetWindowText(h,title,title.Capacity)>0 && !string.IsNullOrWhiteSpace(title.ToString()))
                list.Add(new(h,title.ToString().Trim(),r,r));
            return true;
        },0);
        return list;
    }
}

// Observe only pointer coordinates inside the selected target, only while recording.
// There is no keyboard hook. The independent clock omits paused time.
internal sealed class MouseTrack : IDisposable
{
    private delegate nint MouseProc(int code,nint wp,nint lp);
    [DllImport("user32", SetLastError=true)] static extern nint SetWindowsHookExW(int id,MouseProc fn,nint instance,uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] static extern nint CallNextHookEx(nint hook,int code,nint wp,nint lp);
    [DllImport("kernel32")] static extern nint GetModuleHandleW(nint name);
    [DllImport("user32")] static extern nint WindowFromPoint(Native.Point point);
    [DllImport("user32")] static extern nint GetAncestor(nint window,uint flags);
    [DllImport("user32")] static extern bool GetCursorPos(out Native.Point point);
    private readonly MouseProc _proc;
    private readonly RecorderSession _session;
    private readonly nint _toolbar,_window;
    private nint _hook;
    private double _lastMove=-1;
    private readonly List<PointerSample> _samples=[];
    public IReadOnlyList<PointerSample> Samples => _samples;
    public bool Paused {get;set;}
    public nint Menu {get;set;}

    public MouseTrack(RecorderSession session,nint toolbar,nint window)
    {
        _session=session;
        _toolbar=toolbar;
        _window=window;
        _proc=Hook;
        _hook=SetWindowsHookExW(14,_proc,GetModuleHandleW(0),0);
        if(_hook==0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"无法跟踪鼠标位置");
        if(GetCursorPos(out var point))Sample(point,0,false);
    }
    private void Sample(Native.Point pt,double time,bool click)
    {
        bool Covers(nint window)=>window!=0 && Native.IsWindowVisible(window) &&
            Native.GetWindowRect(window,out var bounds) && bounds.Contains(pt.X,pt.Y);
        bool overBar=Covers(_toolbar)||Covers(Menu);
        bool visible=_window==0 || GetAncestor(WindowFromPoint(pt),2)==_window;
        var sample=PointerMapper.Map(time,pt.X,pt.Y,click,_session.Bounds,overBar,visible);
        if(sample!=null)_samples.Add(sample);
        else if(_samples.Count>0 && _samples[^1].Visible)
            _samples.Add(new PointerSample(time,0,0,false,Visible:false));
    }
    private nint Hook(int code,nint wp,nint lp)
    {
        if(code>=0 && !Paused && (int)wp is 0x200 or 0x201 or 0x204)
        {
            try
            {
                bool click=wp!=0x200;
                double time=_session.Elapsed;
                if(click || time-_lastMove>=1.0/60)
                {
                    if(!click)_lastMove=time;
                    var pt=Marshal.PtrToStructure<Native.Point>(lp);
                    Sample(pt,time,click);
                }
            }
            catch { /* A window can disappear during capture. Never unwind across the OS callback. */ }
        }
        return CallNextHookEx(0,code,wp,lp);
    }
    public void Dispose()
    {
        if(_hook!=0){UnhookWindowsHookEx(_hook);_hook=0;}
        GC.KeepAlive(_proc);
    }
}
