using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace DogSC;

public sealed partial class EditorView
{
    // Mac reference images, normalised to a 1440 × 942 logical window.
    private const uint Surface = 0xfcfcfc, BackgroundColor = 0xf2f2f2, Divider = 0xe1e1e3, Raised = 0xeeeeef;
    private const uint Ink = 0x181b22, Muted = 0x595e69, Blue = 0x2d5ebe, Mint = 0x147664;
    private const uint Contrast = 0xfffffe, RailSurface = 0xffffff, Tint = 0xeaf0fa;
    private static FontFamily UiFont => AppFonts.Text;
    private static readonly Dictionary<(uint, byte), SolidColorBrush> Paints = new();
    private static bool _dark;
    private static bool _animate = new UISettings().AnimationsEnabled;
    private static readonly List<WeakReference<EditorView>> Editors = [];
    private readonly StackPanel _headerExtras = Row(3), _secondaryTools = Row(2);
    private readonly Button _theme = Tool((Symbol)0xE706, "切换浅色与深色");
    private readonly Button _presetButton = Tool(Symbol.Library, "场景预设", text:"场景预设");
    private readonly Dictionary<Studio, Button> _railButtons = [];
    private readonly Border _indicator = new() { Height = 16, Width = 3, CornerRadius = new CornerRadius(2),
        Background = Brush(Blue), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(3, 0, 0, 0), IsHitTestVisible = false, RenderTransform = new TranslateTransform() };
    private static Color Tone(uint rgb, byte alpha)
    {
        uint c = !_dark ? rgb : rgb switch
        {
            Surface or RailSurface => 0x141414, Raised => 0x242424, BackgroundColor => 0x0a0a0a,
            Divider => 0x343436, Ink => 0xf3f3f5, Muted => 0xadb1b8, Blue => 0x88c3ff,
            Contrast => 0x112338, Tint => 0x1e3550, Mint => 0x78dcc4, _ => rgb
        };
        return Color.FromArgb(alpha,(byte)(c>>16),(byte)(c>>8),(byte)c);
    }

    private static SolidColorBrush Brush(uint rgb, byte alpha = 255)
    {
        if (!Paints.TryGetValue((rgb,alpha), out var brush))
            Paints[(rgb,alpha)] = brush = new(Tone(rgb, alpha));
        return brush;
    }

    private static void ChangeTheme()
    {
        _dark = !_dark;
        foreach (var (key,b) in Paints) b.Color = Tone(key.Item1, key.Item2);
        Editors.RemoveAll(w => !w.TryGetTarget(out var e) || e._disposed);
        foreach (var w in Editors)
            if (w.TryGetTarget(out var e))
            {
                e.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
                e._theme.Content = Glyph(_dark ? Symbol.Clear : (Symbol)0xE706);
                Reveal(e._theme,0);
            }
    }

    private static void Tween(DependencyObject element, string property, double from, double to,
        int duration, bool independent = true, int delay = 0)
    {
        var group = new Storyboard();
        var animation = new DoubleAnimation
        {
            From = from, To = to, BeginTime = TimeSpan.FromMilliseconds(_animate ? delay : 0),
            Duration = TimeSpan.FromMilliseconds(_animate ? duration : 0), EnableDependentAnimation = !independent,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, element);
        Storyboard.SetTargetProperty(animation, property);
        group.Children.Add(animation);
        group.Begin();
    }

    private static void Reveal(FrameworkElement view, double distance = 4, bool sideways = false)
    {
        Tween(view, "Opacity", _animate ? .06 : 1, 1, 140);
        if (distance == 0) return;
        var move = new TranslateTransform();
        view.RenderTransform = move;
        Tween(move, sideways ? "X" : "Y", distance, 0, 245);
    }

    private static void Feedback(Button button)
    {
        button.PointerEntered+=(_,_)=>{ if(_animate)Tween(button, "Opacity", .78, 1, 146); };
        button.Resources["ButtonBackgroundPointerOver"] = Brush(Ink, 15);
        button.Resources["ButtonBackgroundPressed"] = Brush(Ink, 27);
        button.Resources["ButtonForegroundPointerOver"] = Brush(Ink);
        button.Resources["ButtonForegroundPressed"] = Brush(Ink);
    }

    private static Button Plain(string text, string help, Action action, bool selected = false)
    {
        var b = new Button { Content = Label(text,12,selected ? Blue : Ink,true), Background=Brush(selected ? Tint : Raised),
            BorderThickness = new Thickness(0), Padding = new Thickness(9,4,9,4), MinHeight = 26,
            CornerRadius = new CornerRadius(6), HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(b,help);
        ToolTipService.SetToolTip(b,help);
        b.Click += (_,_)=>action();
        Feedback(b);
        return b;
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint wp, nint lp);
    private void Maximise() => ShowWindow(_hwnd, IsZoomed(_hwnd) ? 9 : 3);

    private StackPanel WindowCaptionButtons()
    {
        var group = Row(0);
        // Fill the title bar, including its top and right edges. The Viewbox can
        // shrink to 86%, so keep at least 46 logical pixels of width per target.
        (Button Button, FontIcon Icon) CaptionButton(string id, string tip, int icon, Action click, bool close = false)
        {
            var glyph = Glyph((Symbol)icon,14);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.IsTextScaleFactorEnabled = false;
            var button = new Button { Width=54, Height=48, MinWidth=0, MinHeight=0, Padding=new Thickness(0), Content=glyph,
                HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
                Background=Brush(0,0), Foreground=Brush(Ink), BorderThickness=new Thickness(0), CornerRadius=new CornerRadius(0) };
            var activeInk = close ? new SolidColorBrush(Microsoft.UI.Colors.White) : Brush(Ink);
            button.Resources["ButtonBackgroundPointerOver"] = close ? Brush(0xc42b1c) : Brush(Ink,17);
            button.Resources["ButtonBackgroundPressed"] = close ? Brush(0xa32114) : Brush(Ink,31);
            button.Resources["ButtonForegroundPointerOver"] = activeInk;
            button.Resources["ButtonForegroundPressed"] = activeInk;
            AutomationProperties.SetAutomationId(button,id);
            AutomationProperties.SetName(button,tip);
            ToolTipService.SetToolTip(button,tip);
            button.Click+=(_,_)=>click();
            group.Children.Add(button);
            return (button,glyph);
        }
        CaptionButton("MinimizeWindow","最小化",0xE921,()=> ShowWindow(_hwnd,6));
        var maximize = CaptionButton("MaximizeRestoreWindow","最大化",0xE922,Maximise);
        CaptionButton("CloseWindow","关闭剪辑台",0xE8BB,()=> PostMessageW(_hwnd,0x10,0,0),close:true);
        bool showingRestore = false;
        void UpdateMaximize()
        {
            var isMaximized = IsZoomed(_hwnd);
            if (showingRestore == isMaximized) return;
            showingRestore = isMaximized;
            var label = isMaximized ? "还原" : "最大化";
            maximize.Icon.Glyph = char.ConvertFromUtf32(isMaximized ? 0xE923 : 0xE922);
            AutomationProperties.SetName(maximize.Button,label);
            ToolTipService.SetToolTip(maximize.Button,label);
        }
        group.Loaded+=(_,_)=>UpdateMaximize();
        SizeChanged+=(_,_)=>UpdateMaximize();
        maximize.Button.PointerEntered+=(_,_)=>UpdateMaximize();
        return group;
    }

    private Border Header()
    {
        Editors.Add(new(this));
        // Only the flexible middle column is handed to Window.SetTitleBar.
        // Project actions, export actions and caption buttons remain client controls.
        var head = Columns(0,-1,0,0);
        head.Height = 48;
        var left = Row(4);
        left.Margin = new Thickness(13,0,0,0);
        var home = Tool(Symbol.Home,"返回录制页并保存工程",Leave);
        home.Content = new Image { Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///dog.png")), Width=18,Height=18 };
        left.Children.Add(home);
        _projectName.FontSize = 15;
        _projectName.TextTrimming = TextTrimming.CharacterEllipsis;
        _projectName.Text = _project.Name;
        _projectName.DoubleTapped+=(_,_)=>RenameProject();
        ToolTipService.SetToolTip(_projectName,_project.ProjectFile);
        left.Children.Add(_projectName);
        left.Children.Add(Tool(Symbol.Edit,"重命名工程",RenameProject));
        left.Children.Add(Tool(Symbol.Folder,"在资源管理器中定位工程",OpenFolder));
        left.Children.Add(Tool(Symbol.Save,"保存工程  Ctrl+S",()=>SaveProject()));
        Place(head,left);
        _status.Margin = new Thickness(5,0,8,0);
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        TitleHandle = new Grid { Background=Brush(0,0), Children = { _status } };
        Place(head,TitleHandle,column:1);
        var right = Row(4);
        right.Margin = new Thickness(0,0,8,0);
        _presetButton.Background = Brush(0,0);
        _presetButton.Click+=(_,_)=>ScenePresets();
        _headerExtras.Children.Add(_presetButton);
        _theme.Click+=(_,_)=>ChangeTheme();
        _headerExtras.Children.Add(_theme);
        _headerExtras.Children.Add(Tool(Symbol.Setting,"体验设置",Preferences));
        _headerExtras.Children.Add(Rule());
        right.Children.Add(_headerExtras);
        _inspectorButton.Click+=(_,_)=>SetInspector(true);
        _inspectorButton.Content=Glyph(Symbol.DockRight);
        right.Children.Add(_inspectorButton);
        var options = Tool((Symbol)0xE945, "导出偏好",ExportPreferences,"导出偏好");
        options.Background = Brush(0,0);
        right.Children.Add(options);
        var export = Tool((Symbol)0xE8A7, "导出 MP4  Ctrl+E", Export,"导出",true);
        export.Height=32; export.Width=72; export.CornerRadius=new CornerRadius(10);
        right.Children.Add(export);
        Place(head,right,column:2);
        Place(head,WindowCaptionButtons(),column:3);
        var optionsLabel = options.Content;
        var optionsPadding = options.Padding;
        var optionsGlyph = Glyph((Symbol)0xE945);
        bool iconOnly = false;
        head.SizeChanged += (_,e) =>
        {
            // Measure in the same logical units as the Viewbox-scaled toolbar.
            var width = e.NewSize.Width;
            var compact = width < 760;
            if (compact != iconOnly)
            {
                iconOnly = compact;
                options.Content = compact ? optionsGlyph : optionsLabel;
                options.Padding = compact ? new Thickness(6,0,7,0) : optionsPadding;
            }
            _projectName.Visibility = width < 600 ? Visibility.Collapsed : Visibility.Visible;
        };
        return new Border { Background=Brush(Surface),Child=head,BorderBrush=Brush(Divider),BorderThickness=new Thickness(0,0,0,1) };
    }

    private void OpenFolder()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_project.ProjectFile}\"") { UseShellExecute=true }); }
        catch(Exception ex){Status(ex.Message,true);}
    }

    private async void RenameProject()
    {
        var name = new TextBox { Text=_project.Name,MaxLength=100,MinWidth=280 };
        name.SelectAll();
        var modal=Modal("重命名工程",name,"保存");
        modal.Opened+=(_,_)=>name.Focus(FocusState.Programmatic);
        if(await AskAsync(modal)!=ContentDialogResult.Primary || name.Text.Trim()==_project.Name)return;
        if(_project.Rename(name.Text))EditApplied();
        else Status("请输入有效的工程名。",true);
    }

    private void SetInspector(bool open)
    {
        _inspectorVisible = _showOnNarrow = open;
        if(open && ActualWidth<980) ShowSide(Studio.None);
        UpdateLayoutWidths();
    }

    private Border Rail()
    {
        var rail = new Grid();
        var list = new StackPanel { Margin=new Thickness(0,10,0,0),Spacing=7 };
        var bottom = new StackPanel { VerticalAlignment=VerticalAlignment.Bottom,Spacing=6,Margin=new Thickness(0,0,0,9) };
        void Nav(Studio side, string text, FrameworkElement glyph, string hint)
        {
            var group = new StackPanel { Spacing=4,HorizontalAlignment=HorizontalAlignment.Center };
            glyph.HorizontalAlignment=HorizontalAlignment.Center;
            var label = Label(text,10,Ink,true);
            label.HorizontalAlignment=HorizontalAlignment.Center;
            group.Children.Add(glyph);
            group.Children.Add(label);
            var button=new Button { HorizontalAlignment=HorizontalAlignment.Center,Width=42,Height=51,Padding=new Thickness(0),
                BorderThickness=new Thickness(0),Background=Brush(0,0),CornerRadius=new CornerRadius(11),Content=group };
            button.Click+=(_,_)=>ToggleSide(side);
            AutomationProperties.SetName(button,hint);
            ToolTipService.SetToolTip(button,hint);
            Feedback(button);
            _railButtons.Add(side,button);
            list.Children.Add(button);
        }
        Nav(Studio.Media,"素材",Glyph(Symbol.Pictures,17),"素材面板");
        Nav(Studio.Titles,"标题",Glyph(Symbol.Font,17),"标题面板");
        Nav(Studio.Captions,"字幕",Glyph(Symbol.Caption,17),"字幕面板");
        Nav(Studio.Audio,"配乐",Glyph(Symbol.Audio,17),"配乐面板");
        Nav(Studio.Assistant,"助手",AssistantMark(17,Ink),"AI 剪辑面板");
        var record=Tool((Symbol)0xE7C8,"显示或隐藏录制条",()=>ToggleRecorder?.Invoke());
        record.Foreground = Brush(Blue);
        record.HorizontalAlignment=HorizontalAlignment.Center;
        bottom.Children.Add(record);
        var projects = Tool(Symbol.Library,"返回录制与项目",Leave);
        projects.HorizontalAlignment=HorizontalAlignment.Center;
        bottom.Children.Add(projects);
        rail.Children.Add(list); rail.Children.Add(bottom); rail.Children.Add(_indicator);
        rail.SizeChanged+=(_,e)=>bottom.Visibility=e.NewSize.Height<376?Visibility.Collapsed:Visibility.Visible;
        return new Border { Background=Brush(RailSurface),Child=rail,BorderBrush=Brush(Divider),BorderThickness=new Thickness(0,0,1,0) };
    }

    private void UpdateRail(Studio side)
    {
        int i=0;
        foreach(var (name,b) in _railButtons)
        {
            bool active=name==side;
            b.Background = active ? Brush(Tint) : Brush(0,0);
            var stack=(StackPanel)b.Content;
            b.Foreground = ((TextBlock)stack.Children[1]).Foreground = Brush(active ? Blue : Ink);
            if(stack.Children[0] is Microsoft.UI.Xaml.Shapes.Path mark) mark.Stroke=b.Foreground;
            if(active)
            {
                var t=(TranslateTransform)_indicator.RenderTransform;
                Tween(t,"Y",t.Y,27+i*58,245);
            }
            i++;
        }
        _indicator.Visibility = side == Studio.None ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Preferences()
    {
        var animations=new CheckBox {Content="使用界面动画",IsChecked=_animate};
        var night=new CheckBox {Content="深色外观",IsChecked=_dark};
        var snap=new CheckBox{Content="拖动时吸附到标记与焦点",IsChecked=_snap};
        var body=new StackPanel {Spacing=8,MinWidth=305,Children={night,animations,snap,Line(),
            Hint("本软件使用了 MiSans 字体。英文字母与数字使用 Inter。"),
            Hint("空格  播放 / 暂停　　S  分割　　H  定格\nF  添加焦点　　B  框选遮挡　　D  删除\nCtrl+Z  撤销　　Ctrl+I  导入　　Ctrl+E  导出")}};
        var settings = Modal("体验设置",body,"完成");
        settings.SecondaryButtonText = "AI 设置";
        var choice = await AskAsync(settings);
        if (choice == ContentDialogResult.Secondary) { OpenAssistantSettings(); return; }
        if (choice != ContentDialogResult.Primary) return;
        _animate=animations.IsChecked==true;
        _snap=snap.IsChecked==true;
        if((night.IsChecked==true)!=_dark)ChangeTheme();
    }
}
