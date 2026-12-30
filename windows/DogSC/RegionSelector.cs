using System.Runtime.InteropServices;
using static DogSC.Native;

namespace DogSC;

// A real hole in a translucent overlay lets the user see the selected pixels.
// No screenshot of the rest of the desktop is taken.
internal sealed class RegionSelector
{
    private const string ClassName="DogSC.Range.v1";
    private delegate nint Callback(nint h,uint m,nint w,nint l);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public Callback WndProc;
        public int ClassExtra,WindowExtra;
        public nint Instance, Icon, Cursor,Brush,Menu;
        public string Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Paint
    {
        public nint Dc;
        public int Erase;
        public Rect Area;
        public int Restore,Update;
        public fixed byte Reserved[32];
    }
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern ushort RegisterClass(ref WindowClass c);
    [DllImport("kernel32")] static extern nint GetModuleHandleW(nint s);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern nint CreateWindowEx(int ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint inst,nint param);
    [DllImport("user32")] static extern nint LoadCursorW(nint inst,nint resource);
    [DllImport("user32")] static extern bool SetLayeredWindowAttributes(nint hwnd,uint key,byte alpha,uint flags);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] static extern bool InvalidateRect(nint hwnd,nint r,bool erase);
    [DllImport("user32")] static extern nint BeginPaint(nint hwnd,out Paint ps);
    [DllImport("user32")] static extern bool EndPaint(nint hwnd,ref Paint ps);
    [DllImport("user32")] static extern int FillRect(nint dc,ref Rect r,nint brush);
    [DllImport("user32")] static extern nint SetCapture(nint hwnd);
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern nint DefWindowProcW(nint hwnd,uint m,nint w,nint l);
    [DllImport("gdi32")] static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32")] static extern bool DeleteObject(nint gdi);
    [DllImport("gdi32")] static extern int SetBkMode(nint dc,int mode);
    [DllImport("gdi32")] static extern uint SetTextColor(nint dc,uint color);
    [DllImport("gdi32",CharSet=CharSet.Unicode)] static extern nint CreateFont(int h,int w,int e,int o,int weight,uint italic,uint underline,uint strike,uint charset,uint outPrec,uint clip,uint quality,uint pitch,string face);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc,nint o);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int DrawText(nint dc,string text,int count,ref Rect area,uint format);

    private static readonly Callback Handler=Dispatch;
    private static RegionSelector? current;
    private static bool registered;
    private readonly TaskCompletionSource<Rect?> result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Rect monitor;
    private readonly double scale;
    private bool dragging,finished;
    private int sx,sy;
    private Rect area;
    private RegionSelector(Target display) => (monitor,scale)=(display.Area,Scale(display.Handle));
    public static Task<Rect?> Pick(Target display)
    {
        if(current!=null)throw new InvalidOperationException("已有选区窗口");
        var inst=GetModuleHandleW(0);
        if(!registered)
        {
            var cls=new WindowClass{Name=ClassName,Instance=inst,WndProc=Handler,Cursor=LoadCursorW(0,32515)};
            registered=RegisterClass(ref cls)!=0;
            if(!registered)throw new InvalidOperationException("未能创建选区");
        }
        var r=display.Area;
        var selector=current=new RegionSelector(display);
        nint h=CreateWindowEx(0x80088,ClassName,"DogSC 选取区域",0x80000000,r.Left,r.Top,r.Width,r.Height,0,0,inst,0);
        if(h==0) { current=null; throw new InvalidOperationException("未能显示选区"); }
        SetLayeredWindowAttributes(h,0xFF00FF,176,3);
        ShowWindow(h,5);
        SetForegroundWindow(h);
        return selector.result.Task;
    }
    private static nint Dispatch(nint h,uint m,nint w,nint l)
        =>current?.Handle(h,m,w,l)??DefWindowProcW(h,m,w,l);
    private void Finish(nint h,Rect? value)
    {
        if(finished)return;
        finished=true;
        if(dragging)ReleaseCapture();
        DestroyWindow(h);
        current=null;
        result.TrySetResult(value);
    }
    private nint Handle(nint h,uint msg,nint wp,nint lp)
    {
        int x=Math.Clamp((int)(short)(long)lp,0,monitor.Width);
        int y=Math.Clamp((int)(short)((long)lp>>16),0,monitor.Height);
        switch(msg)
        {
            case 0x100 when wp==27: case 0x204: case 0x10: case 0x8:
                Finish(h,null);return 0;
            case 0x201:
                dragging=true;sx=x;sy=y;SetCapture(h);return 0;
            case 0x200 when dragging: case 0x202 when dragging:
                area=new Rect(Math.Min(x,sx),Math.Min(y,sy),Math.Abs(x-sx)&~1,Math.Abs(y-sy)&~1);
                if(msg==0x202)
                {
                    if(area.Width>=64 && area.Height>=64)
                        Finish(h,new Rect(monitor.Left+area.Left,monitor.Top+area.Top,area.Width,area.Height));
                    else { dragging=false;ReleaseCapture(); InvalidateRect(h,0,false); }
                }
                else InvalidateRect(h,0,false);
                return 0;
            case 0xf:
                var dc=BeginPaint(h,out var ps);
                var full=new Rect(0,0,monitor.Width,monitor.Height);
                Fill(dc,full,0x180E09);
                string text="拖动鼠标选择录制区域    ·    Esc 取消";
                int top=monitor.Height/2-32;
                if(dragging)
                {
                    Fill(dc,new Rect(area.Left-3,area.Top-3,area.Width+6,area.Height+6),0xFFAD75);
                    Fill(dc,area,0xFF00FF);
                    text=$"{area.Width} × {area.Height}";
                    top=area.Top>70?area.Top-70:Math.Min(area.Bottom+4,monitor.Height-64);
                }
                var textRect=new Rect(0,top,monitor.Width,60);
                SetBkMode(dc,1);SetTextColor(dc,0xffffff);
                var font=CreateFont(-(int)(22*scale),0,0,0,600,0,0,0,1,0,0,5,0,AppFonts.Dimensions.Value);
                var old=SelectObject(dc,font);
                DrawText(dc,text,-1,ref textRect,0x25);
                SelectObject(dc,old); DeleteObject(font);
                EndPaint(h,ref ps);
                return 0;
        }
        return DefWindowProcW(h,msg,wp,lp);
    }
    private static void Fill(nint dc,Rect r,uint color)
    {
        var brush=CreateSolidBrush(color);
        FillRect(dc,ref r,brush);
        DeleteObject(brush);
    }
}
