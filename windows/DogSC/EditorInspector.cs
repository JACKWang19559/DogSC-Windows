using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DogSC;

public sealed partial class EditorView
{
    private readonly Dictionary<string, ScrollViewer> _panels = [];
    private string _inspectorName = "画布";
    private readonly Button _up = Tool(Symbol.Back,"返回画布设置");
    private readonly TextBlock _inspectorHeading = Label("画布",15,Ink,true);
    private readonly TextBlock _currentRange = Label("",11,Muted,true);
    private readonly TextBlock _currentNumber = Label("",11,Blue,true);
    private readonly TextBlock _captionTimes = Label("",11,Muted);
    private readonly TextBox _captionText = new() { Header="文字", FontSize=14, FontFamily=UiFont, Background=Brush(Raised), BorderThickness=new Thickness(0), CornerRadius=new CornerRadius(7), MaxLength=4096, TextWrapping=TextWrapping.Wrap };
    private readonly TextBox _captionTranslation = new() { Header="第二语言",FontSize=14, FontFamily=UiFont, Background=Brush(Raised), BorderThickness=new Thickness(0), CornerRadius=new CornerRadius(7),MaxLength=4096,TextWrapping=TextWrapping.Wrap };
    private Caption? _captionEditing;
    private bool _readingCaption;
    private readonly List<Action<CaptionStyle>> _styleSync = [];
    private static Button DetailButton(string label,string value,Action action,Symbol? icon=null)
    {
        var left=Row(9);
        if(icon.HasValue) left.Children.Add(Glyph(icon.Value,13));
        left.Children.Add(Label(label,12,Ink,true));
        var end=Row(9);
        end.Children.Add(Label(value,12,Muted));
        end.Children.Add(Glyph(Symbol.Forward,10));
        var b=new Button{ Content=Pair(left,end),HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch, Background=Brush(0,0),
            Padding=new Thickness(2,4,3,4),Height=33,BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(6) };
        AutomationProperties.SetName(b,label);
        Feedback(b);
        b.Click+=(_,_)=>action();
        return b;
    }

    private Border InspectorTabs(StackPanel basic)
    {
        SetUpOverlayDrag();
        var grid=new Grid();
        grid.RowDefinitions.Add(new RowDefinition{Height=new GridLength(47)});
        grid.RowDefinitions.Add(new RowDefinition());
        var head=Row(7);
        head.Children.Add(_up);
        _up.Click+=(_,_)=>SwitchInspector("画布");
        head.Children.Add(_inspectorHeading);
        var hide=Tool(Symbol.DockRight,"收起属性面板",()=>SetInspector(false));
        Place(grid,new Border { Child=Pair(head,hide), BorderThickness=new Thickness(0,0,0,1),BorderBrush=Brush(Divider),
            Padding=new Thickness(14,0,10,0) });
        void Tab(string name, FrameworkElement panel)
        {
            var scroller = new ScrollViewer {Content=panel,Visibility=Visibility.Collapsed,IsTabStop=false,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
            _panels[name]=scroller;
            Place(grid,scroller,1);
        }
        var root = new StackPanel { Margin = new Thickness(15,12,15,14) };
        var segment=Row(7);
        segment.Children.Add(new Border{ Background=Brush(Tint),CornerRadius=new CornerRadius(6),
            Child=_currentNumber,Padding=new Thickness(6,4,6,4) });
        segment.Children.Add(_currentRange);
        var edit=Tool(Symbol.Edit,"片段速度与定格",()=>ShowInspector("运镜"));
        root.Children.Add(Pair(segment,edit));
        void Group()
        {
            var line=Line();
            line.Margin=new Thickness(0,10,0,10);
            root.Children.Add(line);
        }
        void Detail(string label, string section, Symbol symbol, Func<VisualSettings,string> value)
        {
            var b=DetailButton(label,"",()=>ShowInspector(section),symbol);
            var summary=(TextBlock)((StackPanel)((Grid)b.Content).Children[1]).Children[0];
            _readVisuals.Add(v=>summary.Text=value(v));
            root.Children.Add(b);
        }
        string[] names=["黑色","海湾","极光","落日","雾白","深蓝","深色网格","浅色网格","深色圆点","流体渐变","浅色圆点","等距网格"];
        string[] pointers=["关闭","箭头","高亮光圈","聚光灯","仅加光圈","纸飞机","圆润箭头","小狗","白色箭头","手套","棉兔","迎春","圣诞","铅笔","像素"];
        root.Children.Add(new Border{Height=8});
        Detail("背景","背景",Symbol.Library,v=>names[(int)v.Background]);
        Detail("布局","背景",Symbol.AllApps,v=>$"边距 {v.Padding*100:0}% · 圆角 {v.Radius*100:0}%");
        Detail("样机","背景",(Symbol)0xE7F4,v=>v.WindowFrame?"窗口":"无");
        Group();
        Detail("光标","光标",Symbol.TouchPointer,v=>v.Cursor==0?"关闭":$"{pointers[(int)v.Cursor]} · {v.CursorScale:0.#} 倍");
        Detail("运镜","运镜",Symbol.ZoomIn,v=>_project.AutoZoom?$"自动 · {_project.ZoomScale:0.##} 倍":"手动");
        Detail("屏幕 3D","背景",Symbol.Rotate,v=>$"{v.Tilt:0}° · {v.Pitch:0}°");
        Detail("画中画","光标",Symbol.TwoPage,v=>v.ShowOverlay?"已显示":"未启用");
        Detail("遮挡","遮挡",Symbol.ProtectedDocument,v=>v.Masks.Length==0?"未启用":$"{v.Masks.Length} 处");
        Group();
        root.Children.Add(Label("全片",11,Muted,true));
        root.Children.Add(DetailButton("按键","添加提示",()=>{ ShowSide(Studio.Titles);AddTitle(TitleKind.Keys);},Symbol.Keyboard));
        root.Children.Add(DetailButton("声音","音量与配乐",()=>ShowSide(Studio.Audio),Symbol.Volume));
        root.Children.Add(DetailButton("字幕","文字与样式",()=>{ShowSide(Studio.Captions);ShowInspector("字幕");},Symbol.Caption));
        Tab("画布",root);
        Tab("运镜",basic);
        Tab("背景",AppearancePanel());
        Tab("光标",OverlayPanel());
        Tab("遮挡",MaskPanel());
        Tab("字幕",CaptionDetail());
        Tab("动效",TitleInspector());
        SwitchInspector("画布");
        return new Border{Child=grid,Background=Brush(Surface),BorderThickness=new Thickness(1,0,0,0),BorderBrush=Brush(Divider)};
    }

    private void ShowInspector(string name)
    {
        SetInspector(true);
        SwitchInspector(name);
    }

    private void SwitchInspector(string name)
    {
        CancelTarget();
        _inspectorName=name;
        _inspectorHeading.Text=name;
        _up.Visibility=name=="画布"?Visibility.Collapsed:Visibility.Visible;
        string selected=name=="按键"?"动效":name;
        foreach(var (key,panel) in _panels)
        {
            panel.Visibility=selected==key?Visibility.Visible:Visibility.Collapsed;
            if(key==selected) Reveal(panel, name=="画布"? -12 : 12, true);
        }
        if(name=="字幕")RefreshCaptionDetail();
    }

    private Grid CursorPalette()
    {
        var grid=Columns(-1,-1,-1,-1);
        var styles = new[]{(6,"圆润箭头","➤"),(8,"白色箭头","➢"),(5,"纸飞机","✈"),(9,"手套","☝"),
            (7,"小狗","🐶"),(10,"棉兔","🐰"),(11,"迎春","🏮"),(12,"圣诞","🎄"),
            (13,"铅笔","✏"),(14,"像素","↖"),(2,"光圈","◉"),(3,"聚光灯","◌")};
        for(int i=0;i<3;i++) grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        for(int i=0;i<styles.Length;i++)
        {
            var (id,label,symbol)=styles[i];
            var icon=Label(symbol,18,id==5 ? Blue:Ink);
            icon.HorizontalAlignment=HorizontalAlignment.Center;
            var body=new StackPanel{Spacing=2,Children={icon,Label(label,10,Muted)}};
            var b=new Button{Content=body,Height=53,HorizontalAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(2),
                CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),Margin=new Thickness(2)};
            AutomationProperties.SetName(b,"选择"+label+"光标");
            _readVisuals.Add(v=>{b.Background=Brush((int)v.Cursor==id?Tint:Raised);b.BorderBrush=(int)v.Cursor==id?Brush(Blue):Brush(0,0);});
            b.Click+=(_,_)=>{ChangeVisual(v=>v with {Cursor=(CursorStyle)id});Reveal(b,0);};
            Place(grid,b,i/4,i%4);
        }
        return grid;
    }

    private StackPanel CaptionDetail()
    {
        var body=new StackPanel { Spacing=7,Margin=new Thickness(16,10,16,15) };
        body.Children.Add(_captionText);
        body.Children.Add(_captionTranslation);
        _captionText.LostFocus+=(_,_)=>CommitLine();
        _captionTranslation.LostFocus+=(_,_)=>CommitLine();
        body.Children.Add(_captionTimes);
        body.Children.Add(Line());
        body.Children.Add(Pair(Label("全部字幕的样式",13,Ink,true), Tool(Symbol.Setting,"字幕样式",CaptionOptions)));
        var weight=Plain("B","字幕加粗",()=>{
            _project.CaptionStyle=_project.CaptionStyle with { Bold=!_project.CaptionStyle.Bold };
            EditApplied();
        });
        var font=Label("MiSans  +  Inter",13,Ink,true);
        body.Children.Add(Pair(new Border { Background=Brush(Raised),Child=font,
            CornerRadius=new CornerRadius(6),Padding=new Thickness(10,4,10,4) },weight));
        var sample=new Border { Width=16,Height=16,CornerRadius=new CornerRadius(4),
            BorderBrush=Brush(Divider),BorderThickness=new Thickness(1) };
        var hex=new TextBox { Width=110,FontSize=14,FontFamily=UiFont,MaxLength=7,
            Background=Brush(Raised),BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(6) };
        AutomationProperties.SetName(hex,"字幕文字颜色");
        _styleSync.Add(s=>{
            weight.Background=Brush(s.Bold?Tint:Raised);
            font.FontFamily=AppFonts.For(s.Bold);
            sample.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,(byte)(s.TextColor>>16),(byte)(s.TextColor>>8),(byte)s.TextColor));
            hex.Text=$"#{s.TextColor:X6}";
        });
        void ApplyColor()
        {
            if(_readingCaption || _disposed)return;
            string text=hex.Text.Trim().TrimStart('#');
            if(text.Length!=6 || !uint.TryParse(text,System.Globalization.NumberStyles.HexNumber,null,out var value))
            {Status("请输入 6 位十六进制颜色");RefreshCaptionDetail();return;}
            if(value==_project.CaptionStyle.TextColor)return;
            _project.CaptionStyle=_project.CaptionStyle with { TextColor=value };
            EditApplied();
        }
        hex.LostFocus+=(_,_)=>ApplyColor();
        hex.KeyDown+=(_,e)=>{if(e.Key==Windows.System.VirtualKey.Enter){ApplyColor();e.Handled=true;}};
        var valueRow=Row(8);valueRow.Children.Add(sample);valueRow.Children.Add(hex);
        body.Children.Add(Pair(Label("文字颜色",12,Muted),valueRow));
        void Slide(string name,int min,int max,Func<CaptionStyle,int> read,Func<CaptionStyle,int,CaptionStyle> set)
        {
            var row=Columns(62,-1,57);
            var slider=new Slider {Minimum=min,Maximum=max,StepFrequency=1, Height=29};
            var amount=Label("",11,Ink,true);
            AutomationProperties.SetName(slider,name);
            var box=new Border { Background=Brush(Raised),CornerRadius=new CornerRadius(6),Height=25,
                Child=amount,Padding=new Thickness(7,1,4,1), Margin=new Thickness(5,0,0,0) };
            Place(row,Label(name,12,Muted));Place(row,slider,column:1);Place(row,box,column:2);
            _styleSync.Add(v=>{slider.Value=read(v);amount.Text=$"{slider.Value:0}%";});
            bool sliding=false;
            void Change()
            {
                if(_readingCaption)return;
                var old=_project.CaptionStyle;
                var style=set(old,(int)slider.Value);
                _captionPreview=null;
                if(old==style)return;
                _project.CaptionStyle=style;
                MarkChanged();RenderViewport();
            }
            slider.AddHandler(PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,_)=>sliding=true),true);
            slider.AddHandler(PointerCaptureLostEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,_)=>{sliding=false;Change();}),true);
            slider.ValueChanged+=(_,_)=>{
                amount.Text=$"{slider.Value:0}%";
                if(_readingCaption)return;
                if(sliding){_captionPreview=set(_project.CaptionStyle,(int)slider.Value);RenderViewport();}
                else Change();
            };
            body.Children.Add(row);
        }
        Slide("字号",2,9,s=>s.Size,(s,v)=>s with {Size=v});
        Slide("底框",0,100,s=>s.Box?s.BoxOpacity:0,(s,v)=>s with {Box=v>0,BoxOpacity=v});
        Slide("离底部",0,80,s=>s.Bottom,(s,v)=>s with {Bottom=v});
        var modes=Columns(-1,-1,-1,-1,-1);
        string[] names=["无","淡入","上浮","弹出","打字"];
        for(int i=0;i<names.Length;i++)
        {
            int k=i;
            var b=Plain(names[i],"字幕动效 "+names[i],()=>{
                if(_project.CaptionStyle.Motion==k)return;
                _project.CaptionStyle=_project.CaptionStyle with{ Motion=k };
                EditApplied();
                if(_project.CaptionAt(_time) is { } c){JumpToCaption(c);TogglePlayback();}
            });
            b.Padding=new Thickness(1); b.HorizontalAlignment=HorizontalAlignment.Stretch;
            _styleSync.Add(s=>b.Background=Brush(s.Motion==k?Tint:Raised));
            Place(modes,b,column:i);
        }
        body.Children.Add(modes);
        var dual=new ToggleSwitch{OnContent="",OffContent="",MinWidth=0};
        AutomationProperties.SetName(dual,"显示第二语言");
        _styleSync.Add(s=>dual.IsOn=s.Bilingual);
        dual.Toggled+=(_,_)=>{
            if(_readingCaption)return;
            _project.CaptionStyle=_project.CaptionStyle with{Bilingual=dual.IsOn}; EditApplied();
        };
        body.Children.Add(Pair(Label("显示第二语言",12,Muted),dual));
        body.Children.Add(Line());
        body.Children.Add(Pair(Plain("起止时间","精确校对字幕",()=>EditCaption(_captionEditing)),
            Plain("删除字幕","删除当前字幕",()=>{
                if(_captionEditing!=null && _project.SetCaptions(_project.Captions.Where(c=>c!=_captionEditing)))EditApplied();
            })));
        return body;
    }

    private CaptionStyle? _captionPreview;
    private void CommitLine()
    {
        if(_disposed || _readingCaption || _captionEditing is not { } old)return;
        var next=old with { Text=_captionText.Text.Trim(),Translation=_captionTranslation.Text.Trim() };
        if(next==old)return;
        if(next.Text.Length==0){_captionText.Text=old.Text;return;}
        if(_project.SetCaptions(_project.Captions.Select(c=>c==old?next:c)))
        {
            _captionEditing=next;MarkChanged();RefreshStudio();DrawTracks();RenderViewport();
        }
    }

    private void RefreshCaptionDetail()
    {
        if(_inspectorName!="字幕")return;
        _readingCaption=true;
        var cue=_project.CaptionAt(_time);
        _captionEditing=cue;
        _captionText.Text=cue?.Text??"";
        _captionTranslation.Text=cue?.Translation??"";
        _captionText.IsEnabled=_captionTranslation.IsEnabled=cue!=null;
        _captionTimes.Text=cue==null?"在左侧选择或添加字幕":$"{Clock(cue.Start)} – {Clock(cue.End)}";
        foreach(var set in _styleSync)set(_project.CaptionStyle);
        _readingCaption=false;
    }
}
