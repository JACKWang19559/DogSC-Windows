using DogSC.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DogSC;

/// <summary>The native editor owns its player, but never writes to the input video.</summary>
public sealed partial class EditorView : Grid, IDisposable
{
    private readonly Project _project;
    private readonly nint _hwnd;
    private readonly string _ffmpegPath;
    private readonly Action _onHome;
    private bool _disposed, _dirty;
    private double _time;
    private int _selection;
    private int _focusIndex = -1;

    public Action? ToggleRecorder { get; set; }
    public FrameworkElement TitleHandle { get; private set; } = null!;
    private readonly Grid _layout = new();
    private readonly Grid _work = new();
    private readonly ColumnDefinition _inspectorColumn = new() { Width = new GridLength(266) };
    private readonly TextBlock _status = Label("", 12, Muted);
    private readonly TextBlock _projectName = Label("", 15, Ink, true);
    private readonly Button _inspectorButton = Tool(Symbol.Setting, "显示或隐藏属性面板");
    private bool _inspectorVisible = true;
    private bool _narrow;

    public EditorView(Project project, nint hwnd, string ffmpegPath, Action onHome)
    {
        _project = project;
        _hwnd = hwnd;
        _ffmpegPath = ffmpegPath;
        _onHome = onHome;
        Background = Brush(BackgroundColor);
        RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        var fpsFile = Path.Combine(Path.GetDirectoryName(_project.ProjectFile)!, "capture-fps.txt");
        try { if (File.Exists(fpsFile) && new FileInfo(fpsFile).Length <= 12 && File.ReadAllText(fpsFile).Trim() == "60")
            _options = _options with { Fps = 60 }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(_layout, Header());
        _work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        _work.ColumnDefinitions.Add(_sideColumn);
        _work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _work.ColumnDefinitions.Add(_inspectorColumn);
        Place(_work, Monitor(), column: 2);
        Place(_work, Inspector(), column: 3);
        Place(_work, StudioSide(), column: 1);
        Place(_work, Rail());
        Place(_layout, _work, row: 1);
        Place(_layout, Timeline(), row: 2);
        var overlay = OperationOverlay();
        SetRowSpan(overlay, 3);
        _layout.Children.Add(overlay);
        Children.Add(new Viewbox { Child = _layout, Stretch = Stretch.Uniform });
        EnableMediaDrop();
        SetUpKeys();
        SizeChanged += (_, e) =>
        {
            var w = e.NewSize.Width;
            var h = e.NewSize.Height;
            if (w < 1 || h < 1) return;
            var scale = Math.Clamp(Math.Min(w / 1440, h / 942), .86, 1.16);
            _layout.Width = w / scale;
            _layout.Height = h / scale;
            _narrow = _layout.Width < 920;
            UpdateLayoutWidths();
        };
        Loaded += OnEditorLoaded;
        ShowSide(_project.Captions.Count > 0 ? Studio.Captions : Studio.None);
        RefreshEditor();
    }

    private void OnEditorLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnEditorLoaded;
        if (_disposed) return;
        OpenVideo();
        Reveal(_work, 0);
        _ = ReadThumbnailsAsync();
    }

    private void UpdateLayoutWidths()
    {
        var visible = _inspectorVisible && (_showOnNarrow || (!_narrow && (_studio == Studio.None || _layout.Width >= 980)));
        _sideColumn.Width = new GridLength(_studio == Studio.None ? 0 :
            _studio == Studio.Assistant ? Math.Clamp(_layout.Width * .24, 266, 360) :
            _layout.Width < 1130 ? 249 : 272);
        _inspectorColumn.Width = new GridLength(!visible ? 0 : _layout.Width < 1130 ? 253 : 296);
        _work.Children[1].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _inspectorButton.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        _status.MaxWidth = Math.Clamp(ActualWidth - 990, 0, 240);
        _projectName.MaxWidth = Math.Clamp(ActualWidth * .16, 90, _narrow ? 115 : 235);
        _headerExtras.Visibility = _narrow ? Visibility.Collapsed : Visibility.Visible;
        _secondaryTools.Visibility = _narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool _showOnNarrow;
    private void Status(string message, bool error = false)
    {
        _status.Text = message;
        _status.Foreground = Brush(error ? 0xff968b : Muted);
        ToolTipService.SetToolTip(_status, string.IsNullOrEmpty(message) ? null : message);
    }

    private static TextBlock Label(string text, double size = 13, uint color = Ink, bool bold = false) =>
        new()
        {
            Text = text, FontSize = AppFonts.Size(size), Foreground = Brush(color), FontFamily = AppFonts.For(bold),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };

    private static FontIcon Glyph(Symbol symbol, double size = 15) => new()
    {
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        Glyph = char.ConvertFromUtf32((int)symbol), FontSize = size,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    // Use the four curves of AppLineIcon.sparkle with a transparent centre.
    private static Microsoft.UI.Xaml.Shapes.Path AssistantMark(double size, uint color)
    {
        Windows.Foundation.Point P(double x, double y) => new((x - 1.5) * size / 17, (y - 1.5) * size / 17);
        var outline = new PathFigure { StartPoint = P(10, 3.5), IsClosed = true, IsFilled = false, Segments = new() };
        outline.Segments.Add(new BezierSegment { Point1 = P(10.6, 6.8), Point2 = P(13.2, 9.4), Point3 = P(16.5, 10) });
        outline.Segments.Add(new BezierSegment { Point1 = P(13.2, 10.6), Point2 = P(10.6, 13.2), Point3 = P(10, 16.5) });
        outline.Segments.Add(new BezierSegment { Point1 = P(9.4, 13.2), Point2 = P(6.8, 10.6), Point3 = P(3.5, 10) });
        outline.Segments.Add(new BezierSegment { Point1 = P(6.8, 9.4), Point2 = P(9.4, 6.8), Point3 = P(10, 3.5) });
        return new()
        {
            Width = size, Height = size, Data = new PathGeometry { Figures = new() { outline } },
            Stroke = Brush(color), StrokeThickness = 1.5 * size / 17, StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
    }

    private static StackPanel Row(double gap) => new()
    {
        Spacing = gap, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center
    };

    private static Border Rule() => new()
    {
        Background = Brush(Divider), Width = 1, Height = 19,
        Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center
    };

    // Negative column widths represent star values, zero is Auto.
    private static Grid Columns(params double[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = width < 0 ? new GridLength(-width, GridUnitType.Star) :
                    width == 0 ? GridLength.Auto : new GridLength(width)
            });
        return grid;
    }

    private static void Place(Grid grid, FrameworkElement child, int row = 0, int column = 0)
    {
        SetRow(child, row);
        SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static Button Tool(Symbol icon, string tooltip, Action? action = null, string? text = null, bool primary = false)
        => Tool(Glyph(icon), tooltip, action, text, primary);

    private static Button Tool(FrameworkElement icon, string tooltip, Action? action = null, string? text = null, bool primary = false)
    {
        var content = Row(7);
        content.Children.Add(icon);
        if (text != null)
            content.Children.Add(Label(text, 13, primary ? Contrast : Ink, primary));
        var button = new Button
        {
            Content = content, Height = 29, MinWidth = 29, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(text != null ? 9 : 6, 0, text != null ? 13 : 7, 0),
            BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush(primary ? Contrast : Ink),
            Background = primary ? Brush(Blue) : text != null ? Brush(Raised) : Brush(0, 0)
        };
        Feedback(button);
        if (primary)
        {
            button.Resources["ButtonBackgroundPointerOver"] = Brush(0x2466cc);
            button.Resources["ButtonBackgroundPressed"] = Brush(0x124b9b);
        }
        if (action != null) button.Click += (_, _) => action();
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        return button;
    }

    private static string Clock(double time, bool precise = true)
    {
        var seconds = Math.Max(0, time);
        var t = precise ? TimeSpan.FromMilliseconds(Math.Round(seconds * 100, MidpointRounding.AwayFromZero) * 10)
                        : TimeSpan.FromSeconds(seconds);
        var main = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        return precise ? $"{main}.{t.Milliseconds / 10:00}" : main;
    }

    private void Leave()
    {
        if (IsBusy || _disposed) return;
        StopPlayback();
        if (!TrySaveBeforeClose()) return;
        Dispose();
        _onHome();
    }

    public bool TrySaveBeforeClose() => !_dirty || SaveProject();

    public void Dispose()
    {
        if (_disposed) return;
        if (_dirty) SaveProject();
        _disposed = true;
        Loaded -= OnEditorLoaded;
        _operationCancellation?.Cancel();
        _assistantScan?.Cancel();
        _assistantScan?.Dispose();
        _assistantImage = null;
        _activeProject?.Dispose();
        _bridge?.Dispose();
        _apiKey.Password = "";
        CloseMusic();
        CloseVideo();
    }
}
