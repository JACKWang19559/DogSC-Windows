using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace DogSC;

public sealed partial class EditorView
{
    private ExportOptions _options = new();
    private bool _sharp, _loop, _snap=true, _seeking;
    private readonly Slider _volume=new() { Minimum=0,Maximum=1,Value=1,StepFrequency=.01,Width=84 };
    private readonly Grid _progressLine=new() { Background=Brush(0,0), Height=16 };
    private readonly Border _played=new() { Height=3,CornerRadius=new CornerRadius(2), Background=Brush(Blue),HorizontalAlignment=HorizontalAlignment.Left };
    private ExportCanvas? _lastCanvas;
    private readonly Button _canvasChoice=Plain("适应","画布比例",()=>{},true);
    private readonly StackPanel _library=new(){Spacing=8};
    private readonly TextBox _search=new(){PlaceholderText="搜索项目素材",Visibility=Visibility.Collapsed};
    private readonly TextBlock _sourceCount=Label("本项目",12,Ink,true);
    private readonly TextBlock _selectionText=Label("",12,Muted);
    private readonly Grid _guides=new(){IsHitTestVisible=false,Visibility=Visibility.Collapsed};
    private static readonly string[] Ratios = ["适应","16:9","9:16","1:1","4:5","4:3"];
    private (int Width,int Height) CanvasSize => new ExportOptions(Canvas:_project.Canvas).GetSize(_project.Width,_project.Height);

    private void UpdateSegment()
    {
        if(_selection<0||_selection>=_project.Clips.Count)return;
        var clip=_project.Clips[_selection];
        _currentNumber.Text=$"第 {_selection+1} 段";
        _currentRange.Text=$"{Clock(StartOf(_selection))} – {Clock(StartOf(_selection)+clip.Duration)}";
        _selectionText.Text=$"第 {_selection+1} 段    {clip.Duration:0.0}s";
    }

    private void RefreshCanvas()
    {
        if (_lastCanvas==_project.Canvas) return;
        _lastCanvas=_project.Canvas;
        ((TextBlock)_canvasChoice.Content).Text=Ratios[(int)_project.Canvas];
        StopVisualPreview();
        if(_initialized)FitVideo();
    }

    private void UpdateSeekLine() => _played.Width = Math.Clamp(_time/Math.Max(.001,_project.TimelineDuration),0,1)*_progressLine.ActualWidth;

    private UIElement IconForRatio()=>Glyph((Symbol)0xE799,14);
    private StackPanel TransportShelf(Grid controls)
    {
        var block=new StackPanel{Spacing=1};
        _progressLine.Children.Add(new Border {Background=Brush(Ink,25),Height=3,CornerRadius=new CornerRadius(2)});
        _progressLine.Children.Add(_played);
        _progressLine.SizeChanged+=(_,_)=>UpdateSeekLine();
        void At(double x)
        {
            if(_progressLine.ActualWidth<=0)return;
            Seek(Math.Clamp(x/_progressLine.ActualWidth,0,1)*_project.TimelineDuration);
            _selection=_runningClip;UpdateSelection();
        }
        _progressLine.PointerPressed+=(_,e)=>{
            StopPlayback();CancelTarget();_seeking=_progressLine.CapturePointer(e.Pointer);
            At(e.GetCurrentPoint(_progressLine).Position.X);
        };
        _progressLine.PointerMoved+=(_,e)=>{if(_seeking)At(e.GetCurrentPoint(_progressLine).Position.X);};
        _progressLine.PointerReleased+=(_,e)=>{if(_seeking)At(e.GetCurrentPoint(_progressLine).Position.X);_progressLine.ReleasePointerCapture(e.Pointer);};
        _progressLine.PointerCaptureLost+=(_,_)=>_seeking=false;
        block.Children.Add(_progressLine);
        controls.Height=36;block.Children.Add(controls);
        var start=Row(2);
        var ratios=new MenuFlyout();
        for(int i=0;i<Ratios.Length;i++)
        {
            var canvas=(ExportCanvas)i;
            var entry=new MenuFlyoutItem{Text=Ratios[i]};
            entry.Click+=(_,_)=>{StopPlayback();if(_project.SetCanvas(canvas))EditApplied();};
            ratios.Items.Add(entry);
        }
        _canvasChoice.Flyout=ratios;
        _canvasChoice.Background=Brush(0,0);
        start.Children.Add(IconForRatio());
        start.Children.Add(_canvasChoice);
        start.Children.Add(Tool(Symbol.Crop,"画布布局与圆角",()=>ShowInspector("背景")));
        start.Children.Add(Tool(Symbol.Add,"添加 MP4 或 Windows 工程  Ctrl+I",AddMedia));
        for(int i=0;i<3;i++)
        {
            _guides.RowDefinitions.Add(new RowDefinition());
            _guides.ColumnDefinitions.Add(new ColumnDefinition());
        }
        for(int i=1;i<3;i++)
        {
            var h=new Border{Background=Brush(0xffffff,150),Height=1,VerticalAlignment=VerticalAlignment.Top};
            var v=new Border{Background=Brush(0xffffff,150),Width=1,HorizontalAlignment=HorizontalAlignment.Left};
            Place(_guides,h,i);SetColumnSpan(h,3);Place(_guides,v,column:i);SetRowSpan(v,3);
        }
        _outputFrame.Children.Add(_guides);
        var guide=Tool(Symbol.ViewAll,"构图辅助线");
        guide.Click+=(_,_)=>{bool on=_guides.Visibility!=Visibility.Visible;_guides.Visibility=on?Visibility.Visible:Visibility.Collapsed;guide.Foreground=Brush(on?Blue:Ink);};
        start.Children.Add(guide);
        var end=Row(2);var speed=Plain("1×","片段速度",()=>ShowInspector("运镜"));speed.Background=Brush(0,0);
        _speed.SelectionChanged+=(_,_)=>((TextBlock)speed.Content).Text=_speed.SelectedItem?.ToString()??"1×";
        end.Children.Add(speed);
        var loop=Tool(Symbol.RepeatAll,"循环播放");
        loop.Click+=(_,_)=>{_loop=!_loop;loop.Foreground=Brush(_loop?Blue:Ink);};end.Children.Add(loop);end.Children.Add(Rule());
        var smooth=Plain("流畅","流畅预览",()=>{});var high=Plain("原画","高精度预览",()=>{});
        var pill=Row(0);pill.Children.Add(smooth);pill.Children.Add(high);
        void Mode(bool sharp)
        {
            _sharp=sharp;smooth.Background=sharp?Brush(0,0):Brush(Surface);high.Background=!sharp?Brush(0,0):Brush(Surface);
            StopVisualPreview();RenderViewport();
        }
        smooth.Click+=(_,_)=>Mode(false);high.Click+=(_,_)=>Mode(true);
        smooth.Background=Brush(Surface);high.Background=Brush(0,0);
        end.Children.Add(new Border{ Background=Brush(Ink,10),Child=pill,CornerRadius=new CornerRadius(7),Padding=new Thickness(2) });
        end.Children.Add(Tool(Symbol.DockRight,"显示或隐藏属性面板",()=>SetInspector(_inspectorColumn.Width.Value==0)));
        end.Children.Add(Tool(Symbol.FullScreen,"最大化或还原剪辑台",Maximise));
        var bar=Pair(start,end);bar.Height=38;
        bar.SizeChanged+=(_,e)=>{pill.Visibility=e.NewSize.Width<411?Visibility.Collapsed:Visibility.Visible;
            guide.Visibility=e.NewSize.Width<355?Visibility.Collapsed:Visibility.Visible;};
        block.Children.Add(bar);
        AutomationProperties.SetName(_volume,"预览音量");
        return block;
    }

    private async void ExportPreferences()
    {
        var body=new StackPanel{Spacing=11,MinWidth=328};
        var dimensions=Label("",13,Blue,true);
        var setting=_options with {Canvas=_project.Canvas};
        ComboBox Menu(string label,string[] names,int index)
        {
            var combo=new ComboBox{ItemsSource=names,SelectedIndex=index,Width=188,HorizontalAlignment=HorizontalAlignment.Right};
            AutomationProperties.SetName(combo,label);
            body.Children.Add(Pair(Label(label),combo));
            return combo;
        }
        var size=Menu("分辨率",["原始尺寸","720p","1080p","4K · 2160p"],(int)setting.Resolution);
        var fps=Menu("帧率",["30 fps","60 fps"],setting.Fps==60?1:0);
        var quality=Menu("视频质量",["小文件","均衡","高清"],(int)setting.Quality);
        var encoder=Menu("H.264 编码器",["软件 · x264","NVIDIA · NVENC","Intel · QSV","AMD · AMF"],(int)setting.Encoder);
        body.Children.Add(Line());body.Children.Add(dimensions);
        body.Children.Add(Hint("设置用于当前工程的本次编辑。导出前会检查硬件编码器，如不可用可切回软件。提高帧率无法补回原片缺失的动作。"));
        void Update()
        {
            setting=setting with { Resolution=(ExportResolution)size.SelectedIndex, Fps=fps.SelectedIndex==1?60:30,
                Quality=(ExportQuality)quality.SelectedIndex,Encoder=(ExportEncoder)encoder.SelectedIndex };
            var (w,h)=setting.GetSize(_project.Width,_project.Height);
            dimensions.Text=$"{w} × {h}    /    {setting.Fps} fps    /    MP4";
        }
        foreach(var menu in new[]{size,fps,quality,encoder})menu.SelectionChanged+=(_,_)=>Update();
        Update();
        if(await AskAsync(Modal("导出偏好",body,"完成"))!=ContentDialogResult.Primary)return;
        _options=setting;
        _projectInfo.Text=dimensions.Text;
        Status(dimensions.Text);
    }

    private void ScenePresets()
    {
        var menu=new MenuFlyout();
        void Item(string name,Func<VisualSettings,VisualSettings> change)
        {
            var item=new MenuFlyoutItem{Text=name};
            item.Click+=(_,_)=>{ChangeVisual(change);ShowInspector("背景");};
            menu.Items.Add(item);
        }
        Item("山野来信 · 流体渐变",v=>v with{Background=Backdrop.Fluid,Padding=.052,Radius=.02,WindowFrame=true,Shadow=true,Tilt=0,Pitch=0,DepthOfField=0,Motion=false});
        Item("画板 · 浅色网格",v=>v with{Background=Backdrop.LightGrid,Padding=.08,Radius=.025,Shadow=true,Tilt=0,Pitch=0,DepthOfField=0,Motion=false});
        Item("透视 · 屏幕 3D",v=>v with{Background=Backdrop.Fluid,Padding=.09,Radius=.02,Shadow=true,Tilt=20,Pitch=-6,Motion=true,DepthOfField=.68});
        Item("原始画面",v=>v with{Background=Backdrop.Black,Padding=0,Radius=0,WindowFrame=false,Shadow=false,Tilt=0,Pitch=0,DepthOfField=0,Motion=false});
        menu.ShowAt(_presetButton);
    }

    private int _mediaFilter;
    private readonly List<Button> _filters=[];
    private int _mediaColumns=3;
    private Grid MediaShelf()
    {
        var shelf=new Grid{Margin=new Thickness(11,0,11,8)};
        shelf.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});shelf.RowDefinitions.Add(new RowDefinition());
        var tools=Row(2);
        tools.Children.Add(Tool(Symbol.Find,"搜索素材",()=>{
            _search.Visibility=_search.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            if(_search.Visibility==Visibility.Visible)_search.Focus(FocusState.Programmatic);else _search.Text="";
        }));
        tools.Children.Add(Plain("＋ 导入","导入素材",AddMedia,true));
        tools.Children.Add(Tool(Symbol.DockLeft,"收起素材面板",()=>ShowSide(Studio.None)));
        var header=Pair(Label("素材",15,Ink,true),tools);header.Height=45;
        var top=new StackPanel{Spacing=9,Children={header,Line(),_search,Pair(_sourceCount,Tool(Symbol.Folder,"项目文件夹",OpenFolder))}};
        var filterRow=Columns(-1,-1,-1,-1);
        foreach (string kind in new[]{"全部","视频","动效","音频"})
        {
            int k=_filters.Count;
            var b=Plain(kind,"筛选"+kind,()=>{_mediaFilter=k;RefreshMedia();});
            b.Padding=new Thickness(1,2,1,2);
            b.HorizontalAlignment=HorizontalAlignment.Stretch;
            _filters.Add(b);
            Place(filterRow,b,column:k);
        }
        top.Children.Add(filterRow);
        shelf.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var sizes=new Slider{Minimum=1,Maximum=3,StepFrequency=1,Value=1,Width=110};
        AutomationProperties.SetName(sizes,"素材卡片大小");
        sizes.ValueChanged+=(_,_)=>{_mediaColumns=4-(int)sizes.Value;RefreshMedia();};
        var display=Row(4);
        display.Children.Add(Tool((Symbol)0xe80a,"小图显示",()=>sizes.Value=1));
        display.Children.Add(Tool((Symbol)0xe8fd,"大图显示",()=>sizes.Value=3));
        display.Children.Add(sizes);
        display.Children.Add(Tool(Symbol.Add,"放大素材",()=>sizes.Value=Math.Min(3,sizes.Value+1)));
        Place(shelf,display,2);
        _search.TextChanged+=(_,_)=>RefreshMedia();
        Place(shelf,top);
        Place(shelf,new ScrollViewer{Content=_library,Margin=new Thickness(0,10,0,0)},1);
        return shelf;
    }

    private void RefreshMedia()
    {
        _library.Children.Clear();
        var total=_project.Sources.Count+_project.Titles.Count+(_project.MusicPath!=null ? 1 : 0);
        _sourceCount.Text=$"本项目   {total}";
        for (int n=0;n<_filters.Count;n++)
        {
            _filters[n].Background=Brush(n==_mediaFilter ? Tint : Surface);
            ((TextBlock)_filters[n].Content).Foreground=Brush(n==_mediaFilter ? Blue : Muted);
        }
        int columns=_mediaColumns;
        var cells=Columns(Enumerable.Repeat(-1d,columns).ToArray());cells.ColumnSpacing=9;cells.RowSpacing=11;
        int i=0;
        for(int index=0;_mediaFilter is 0 or 1 && index<_project.Sources.Count;index++)
        {
            var k=index;
            var video=_project.Sources[k];
            string name=Path.GetFileNameWithoutExtension(video.VideoFile);
            if(!name.Contains(_search.Text,StringComparison.OrdinalIgnoreCase))continue;
            if(i%columns==0)cells.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var card=new StackPanel{Spacing=4};
            var thumb=new Grid { Height=153d/columns,CornerRadius=new CornerRadius(7),Background=Brush(Raised) };
            if(video.Visuals.Masks.Length==0&&_thumbnails.TryGetValue(video.VideoFile,out var frames)&&frames.Count>0)
                thumb.Children.Add(new Image{Source=frames[0],Stretch=Stretch.UniformToFill});
            thumb.Children.Add(new Border{Background=Brush(0x0a101e,183),CornerRadius=new CornerRadius(4),Padding=new Thickness(3),
                Margin=new Thickness(3),Child=Label(Clock(video.Duration,false),10,0xffffff,true),VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Left});
            var b=new Button{Content=thumb,Padding=new Thickness(0),HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(7)};
            ToolTipService.SetToolTip(b,name);
            AutomationProperties.SetName(b,"定位素材 "+name);
            b.Click+=(_,_)=>{
                int clip=_project.Clips.ToList().FindIndex(c=>c.SourceIndex==k);
                if(clip<0){Status("素材已从时间线移除，可点加号重新加入。");return;}
                StopPlayback();Seek(StartOf(clip));_selection=clip;UpdateSelection();RevealNeedle();ShowInspector("画布");
            };
            card.Children.Add(b);
            var text=Label(name,11);text.TextTrimming=TextTrimming.CharacterEllipsis;
            var add=Tool(Symbol.Add,"追加 "+name,()=>AppendSource(k));
            add.Padding=new Thickness(2);add.MinWidth=19;add.Width=19;add.Height=22;
            card.Children.Add(Pair(text,add));
            Place(cells,card,i/columns,i%columns);i++;
        }
        void Card(string name, string hint, string badge, string details, Action select)
        {
            if(!name.Contains(_search.Text,StringComparison.OrdinalIgnoreCase))return;
            if(i%columns==0)cells.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var card=new StackPanel{Spacing=5};
            var thumb=Columns(0,-1);
            thumb.Padding=new Thickness(5);thumb.Height=153d/columns;
            var number=Label(badge,11,Contrast,true);
            number.HorizontalAlignment=HorizontalAlignment.Center;
            Place(thumb,new Border{CornerRadius=new CornerRadius(5),Width=24,Height=24,Child=number,Background=Brush(Blue)});
            var sample=Label(details,11,Ink,true);sample.TextTrimming=TextTrimming.CharacterEllipsis;
            sample.Margin=new Thickness(4,0,0,0);
            Place(thumb,sample,column:1);
            var button=new Button{Background=Brush(Raised),Content=thumb,BorderBrush=Brush(Divider),
                HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                CornerRadius=new CornerRadius(7),Padding=new Thickness(0)};
            AutomationProperties.SetName(button,hint);
            ToolTipService.SetToolTip(button,details);
            button.Click+=(_,_)=>select();
            card.Children.Add(button);
            var label=Label(name,11);label.TextTrimming=TextTrimming.CharacterEllipsis;
            card.Children.Add(label);
            Place(cells,card,i/columns,i%columns);i++;
        }
        if(_mediaFilter is 0 or 2)
            for(int j=0;j<_project.Titles.Count;j++)
            {
                int k=j;
                var cue=_project.Titles[j];
                var badge=cue.Kind switch {TitleKind.Step=>$"{cue.Number:00}", TitleKind.Keys=>"K",_=>"T"};
                Card(cue.Text,"定位动效 "+cue.Text,badge,cue.Text,()=>SelectTitle(k));
            }
        if(_mediaFilter is 0 or 3 && _project.MusicPath is string music)
            Card(Path.GetFileName(music),"定位背景音乐","♫",Clock(_project.Mix.MusicDuration,false),()=>ShowSide(Studio.Audio));
        _library.Children.Add(cells);
        if(i==0)_library.Children.Add(Hint("没有匹配的素材"));
    }

    private void AppendSource(int index)
    {
        StopPlayback();
        var start=_project.TimelineDuration;
        if(!_project.ReuseSource(index))return;
        _time=start;_selection=_project.Clips.Count-1;_focusIndex=-1;
        EditApplied();
        RevealNeedle();
    }
}
