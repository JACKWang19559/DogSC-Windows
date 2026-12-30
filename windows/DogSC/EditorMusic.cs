using System.Diagnostics;
using System.Globalization;
using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DogSC;

public sealed partial class EditorView
{
    private readonly Slider _mainGain = new(), _songGain = new();
    private readonly NumberBox _songOffset = new(), _fadeIn = new(), _fadeOut = new();
    private readonly TextBlock _songTitle = Label("", 13, Ink, true), _songLength = Label("", 12, Muted);
    private readonly TextBlock _songRange = Hint("");
    private readonly Button _songPlay = Tool(Symbol.Play, "从配乐位置播放或暂停");
    private readonly StackPanel _songControls = new() { Spacing = 10 };
    private readonly Grid _songWave = new() { Height = 31, Background = Brush(0, 0) };
    private readonly Border[] _songBars = new Border[56];
    private readonly Dictionary<string, string> _songNames = new(StringComparer.OrdinalIgnoreCase);
    private Button? _pickSong;
    private Border? _songCard;
    private TextBlock? _noSong;
    private bool _loadingAudio, _songPlaying, _songReady, _songButtonPaused;
    private int _playedBars = -1;
    private AudioMix? _pendingMix;
    private string? _songFile, _waveFile;
    private CancellationTokenSource? _waveCancel;
    private MediaPlayer? _songPlayer;
    private MediaSource? _songSource;
    private long _songLastSeek;

    private FrameworkElement AudioShelf()
    {
        var root = new Grid { Margin = new Thickness(12, 0, 12, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition());
        Place(root, Pair(Label("配乐", 15, Ink, true), Tool(Symbol.DockLeft, "收起配乐面板", () => ShowSide(Studio.None))));
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Line());
        _pickSong = Plain("＋  添加本地配乐", "添加本地配乐", ChooseSong);
        _pickSong.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(_pickSong);
        _noSong = Hint("可导入 MP3、M4A、WAV 等本地音频。配乐会随工程一起保存。");
        panel.Children.Add(_noSong);

        var card = new StackPanel { Spacing = 6 };
        var song = Columns(34, -1, 0, 30);
        _songPlay.Width = _songPlay.Height = 26;
        _songPlay.MinWidth = 26;
        _songPlay.Padding = new Thickness(0);
        _songPlay.Content = Glyph(Symbol.Play, 12);
        _songPlay.Foreground = Brush(Blue);
        _songPlay.CornerRadius = new CornerRadius(14);
        _songPlay.Background = Brush(Tint);
        _songPlay.Click += (_, _) =>
        {
            var mix = _project.Mix;
            if (!_playing && (_time < mix.Offset || _time >= mix.Offset + mix.MusicDuration ||
                              _time >= _project.TimelineDuration - .001))
                Seek(Math.Max(0, mix.Offset));
            TogglePlayback();
        };
        _songTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _songTitle.Margin = new Thickness(3, 0, 6, 0);
        Place(song, _songPlay);
        Place(song, _songTitle, column: 1);
        Place(song, _songLength, column: 2);
        Place(song, Tool(Symbol.Delete, "移除配乐", () =>
        {
            StopPlayback();
            if (_project.RemoveMusic()) { EditApplied(); Status("已移除配乐，可撤销"); }
        }), column: 3);
        card.Children.Add(song);
        for (var i = 0; i < _songBars.Length; i++)
        {
            _songWave.ColumnDefinitions.Add(new ColumnDefinition());
            var bar = _songBars[i] = new Border
            {
                Width = 2.3, Height = 2, CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center, Background = Brush(Muted, 150)
            };
            Place(_songWave, bar, column: i);
        }
        ToolTipService.SetToolTip(_songWave, "单击波形定位到对应画面");
        _songWave.PointerPressed += (_, e) =>
        {
            if (_songWave.ActualWidth <= 0) return;
            var fraction = e.GetCurrentPoint(_songWave).Position.X / _songWave.ActualWidth;
            StopPlayback();
            Seek(_project.Mix.Offset + fraction * _project.Mix.MusicDuration);
            _selection = _runningClip;
            UpdateSelection();
            e.Handled = true;
        };
        card.Children.Add(_songWave);
        _songCard = new Border { CornerRadius = new CornerRadius(10), Child = card, Background = Brush(Raised),
            Padding = new Thickness(10, 8, 9, 8) };
        panel.Children.Add(_songCard);
        panel.Children.Add(Line());
        panel.Children.Add(Pair(Label("混音", 13, Ink, true), Plain("重置", "重置混音和配乐时间", () =>
        {
            var mix = _project.Mix;
            SaveMix(new AudioMix(MusicFile: mix.MusicFile, MusicDuration: mix.MusicDuration));
        })));
        panel.Children.Add(GainControl("主片音量", _mainGain, (m, v) => m with { MainVolume = v }));
        _songControls.Children.Add(GainControl("配乐音量", _songGain, (m, v) => m with { MusicVolume = v }));
        _songControls.Children.Add(Line());
        _songControls.Children.Add(Pair(Label("配乐时间", 13, Ink, true),
            Plain("对齐播放头", "让配乐从当前播放头开始", () => SaveMix(_project.Mix with
            {
                Offset = Math.Min(86400, Math.Round(_time, 3))
            }))));
        _songControls.Children.Add(SongTiming("偏移（秒）", _songOffset, -86400, 86400, (m, v) => m with { Offset = v }));
        _songControls.Children.Add(_songRange);
        _songControls.Children.Add(SongTiming("淡入（秒）", _fadeIn, 0, 60, (m, v) => m with { FadeIn = v }));
        _songControls.Children.Add(SongTiming("淡出（秒）", _fadeOut, 0, 60, (m, v) => m with { FadeOut = v }));
        _songControls.Children.Add(Hint("正偏移会延后播放，负偏移会跳过配乐开头。"));
        panel.Children.Add(_songControls);
        Place(root, new ScrollViewer { Content = panel, HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 4, 8) }, 1);
        return root;
    }

    private FrameworkElement GainControl(string label, Slider slider, Func<AudioMix, double, AudioMix> change)
    {
        slider.Maximum = 200;
        slider.StepFrequency = 1;
        slider.Height = 30;
        AutomationProperties.SetName(slider, label);
        var value = Label("", 12, Blue, true);
        var row = new StackPanel();
        row.Children.Add(Pair(Label(label), value));
        row.Children.Add(slider);
        // Preview continuously, but keep one undo step per drag.
        bool dragging = false;
        void Finish(object sender, PointerRoutedEventArgs args)
        {
            if (!dragging) return;
            dragging = false;
            if (_pendingMix is { } pending) SaveMix(pending);
        }
        slider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => dragging = true), true);
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler(Finish), true);
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Finish), true);
        void Display() => value.Text = $"{slider.Value:0}%";
        Display();
        slider.ValueChanged += (_, _) =>
        {
            Display();
            if (_loadingAudio) return;
            var next = change(_project.Mix, slider.Value / 100);
            if (!dragging) SaveMix(next);
            else { _pendingMix = next; SyncMusic(); }
        };
        return row;
    }

    private FrameworkElement SongTiming(string label, NumberBox box, int min, int max,
        Func<AudioMix, double, AudioMix> change)
    {
        AutomationProperties.SetName(box, label);
        box.Minimum = min;
        box.Maximum = max;
        box.Width = 118;
        box.SmallChange = .1;
        box.LargeChange = 1;
        box.SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact;
        box.ValueChanged += (_, _) =>
        {
            if (_loadingAudio) return;
            if (!double.IsFinite(box.Value)) { RefreshAudio(); return; }
            SaveMix(change(_project.Mix, Math.Round(box.Value, 3)));
        };
        return Pair(Label(label), box);
    }

    private void SaveMix(AudioMix next)
    {
        _pendingMix = null;
        if (_disposed) return;
        try { if (_project.SetMix(next)) MarkChanged(); }
        catch (Exception ex) { Status(ex.Message, true); }
        RefreshAudio();
    }

    private async void ChooseSong()
    {
        if (_disposed || IsBusy || _dialogOpen) return;
        StopPlayback();
        string path;
        _dialogOpen = true;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary,
                ViewMode = PickerViewMode.List, CommitButtonText = "添加配乐" };
            foreach (var ext in new[] { ".mp3", ".m4a", ".wav", ".flac", ".aac", ".ogg", ".mp4" })
                picker.FileTypeFilter.Add(ext);
            InitializeWithWindow.Initialize(picker, _hwnd);
            var file = await picker.PickSingleFileAsync();
            if (_disposed || file == null) return;
            path = file.Path;
        }
        catch (Exception ex) { Status("无法选择配乐，" + ex.Message, true); return; }
        finally { _dialogOpen = false; }
        await RunMediaOperation(import: true, job: async (_, token) =>
        {
            _progress.IsIndeterminate = true;
            await _project.ImportMusicAsync(path, _ffmpegPath, token);
            if (_disposed) return;
            _songNames[_project.MusicPath!] = Path.GetFileNameWithoutExtension(path);
            EditApplied();
            Status("配乐已添加到工程，可在左侧调整音量和时间");
        }, title: "添加配乐", detail: Path.GetFileName(path));
    }

    private void RefreshAudio()
    {
        if (_disposed || _pickSong == null) return;
        var mix = _project.Mix;
        var file = _project.MusicPath;
        var hasMusic = file != null;
        _loadingAudio = true;
        try
        {
            ((TextBlock)_pickSong.Content).Text = hasMusic ? "替换本地配乐" : "＋  添加本地配乐";
            AutomationProperties.SetName(_pickSong, hasMusic ? "替换本地配乐" : "添加本地配乐");
            _noSong!.Visibility = hasMusic ? Visibility.Collapsed : Visibility.Visible;
            _songCard!.Visibility = _songControls.Visibility = hasMusic ? Visibility.Visible : Visibility.Collapsed;
            _mainGain.IsEnabled = _project.HasAudio;
            _mainGain.Value = mix.MainVolume * 100;
            _songGain.Value = mix.MusicVolume * 100;
            _songOffset.Value = mix.Offset;
            _fadeIn.Value = mix.FadeIn;
            _fadeOut.Value = mix.FadeOut;
            if (file != null)
            {
                _songTitle.Text = _songNames.GetValueOrDefault(file, "本地配乐");
                ToolTipService.SetToolTip(_songTitle, _songTitle.Text);
                _songLength.Text = Clock(mix.MusicDuration, false);
                var start = Math.Max(0, mix.Offset);
                var end = Math.Min(_project.TimelineDuration, mix.Offset + mix.MusicDuration);
                _songPlay.IsEnabled = start < end;
                _songRange.Text = start < end ? $"播放区间  {Clock(start)} – {Clock(end)}" : "配乐在成片范围外，请调整偏移。";
                _songRange.Foreground = Brush(start < end ? Muted : Blue);
            }
        }
        finally { _loadingAudio = false; }
        if (_waveFile != file) LoadSongWave(file, mix.MusicDuration);
        SyncMusic();
    }

    private async void LoadSongWave(string? file, double duration)
    {
        _waveCancel?.Cancel();
        _waveFile = file;
        _playedBars = -1;
        foreach (var bar in _songBars) bar.Height = 2;
        if (file == null) return;
        using var cancel = _waveCancel = new CancellationTokenSource();
        try
        {
            // Compute RMS over actual samples, not an illustration. Bound the block size on long tracks.
            var n = Math.Clamp((int)Math.Ceiling(duration * 8000 / _songBars.Length), 1, 80000);
            var start = new ProcessStartInfo(_ffmpegPath)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file", "-f", "mov",
                "-i", file, "-af", $"aresample=8000,aformat=channel_layouts=mono,asetnsamples=n={n}:p=0," +
                "astats=metadata=1:reset=1:measure_perchannel=none:measure_overall=RMS_level," +
                "ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-", "-f", "null", "-" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            using var stop = cancel.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
            });
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var report = await output;
            await errors;
            if (_disposed || cancel.IsCancellationRequested || process.ExitCode != 0) return;
            var values = report.Split('\n').Where(line => line.StartsWith("lavfi.astats.Overall.RMS_level=")).ToArray();
            for (int i = 0; i < values.Length; i++)
            {
                var bar = _songBars[i * _songBars.Length / values.Length];
                var line = values[i];
                if (double.TryParse(line.AsSpan(line.IndexOf('=') + 1), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var db) && double.IsFinite(db))
                    bar.Height = Math.Max(bar.Height, 2 + 26 * Math.Clamp((db + 60) / 56, 0, 1));
            }
        }
        catch (Exception ex)
        {
            if (!_disposed && !cancel.IsCancellationRequested) Status("无法显示配乐波形，" + ex.Message, true);
        }
        finally { if (_waveCancel == cancel) _waveCancel = null; }
    }

    private void SyncMusic()
    {
        if (_disposed) return;
        var mix = _pendingMix ?? _project.Mix;
        var file = _project.MusicPath;
        var gain = _volume.Value;
        try
        {
            var main = Math.Clamp(gain * mix.MainVolume, 0, 1);
            if (_active != null && Math.Abs(_active.Player.Volume - main) > .0001) _active.Player.Volume = main;
            if (_songFile != file)
            {
                ReleaseSong();
                _songFile = file;
                if (file != null)
                {
                    _songSource = MediaSource.CreateFromUri(new Uri(file));
                    _songPlayer = new MediaPlayer { AutoPlay = false, Volume = 0, IsMuted = _muted };
                    _songPlayer.CommandManager.IsEnabled = false;
                    _songPlayer.MediaOpened += SongOpened;
                    _songPlayer.MediaFailed += SongFailed;
                    _songPlayer.Source = _songSource;
                }
            }
            if (file == null) return;
            var elapsed = _time - mix.Offset;
            var played = Math.Clamp((int)(elapsed / mix.MusicDuration * _songBars.Length), 0, _songBars.Length);
            if (_playedBars != played && _songBars[0] != null)
            {
                _playedBars = played;
                for (var i = 0; i < _songBars.Length; i++)
                    _songBars[i].Background = i < played ? Brush(Blue) : Brush(Muted, 150);
            }
            if (_songButtonPaused != _playing)
            {
                _songButtonPaused = _playing;
                _songPlay.Content = Glyph(_playing ? Symbol.Pause : Symbol.Play, 12);
            }
            if (!_songReady || _songPlayer == null) return;
            var start = Math.Max(0, mix.Offset);
            var end = Math.Min(_project.TimelineDuration, mix.Offset + mix.MusicDuration);
            var audible = _time >= start && _time < end;
            var running = audible && _playing && _active is { Ready: true };
            if (!running && _songPlaying) { _songPlayer.Pause(); _songPlaying = false; }
            if (!audible) return;
            // Music runs on the edited timeline at 1x through clip speed changes and holds.
            var session = _songPlayer.PlaybackSession;
            var drift = Math.Abs(session.Position.TotalSeconds - elapsed);
            if (running && (!_songPlaying || (drift > .12 && Stopwatch.GetElapsedTime(_songLastSeek).TotalSeconds > .35)))
            {
                session.Position = TimeSpan.FromSeconds(elapsed);
                _songLastSeek = Stopwatch.GetTimestamp();
            }
            if (_songPlayer.IsMuted != _muted) _songPlayer.IsMuted = _muted;
            var level = gain * mix.MusicVolume;
            if (mix.FadeIn > 0) level *= Math.Clamp((_time - start) / Math.Min(mix.FadeIn, end - start), 0, 1);
            if (mix.FadeOut > 0) level *= Math.Clamp((end - _time) / Math.Min(mix.FadeOut, end - start), 0, 1);
            var volume = Math.Clamp(level, 0, 1);
            if (Math.Abs(_songPlayer.Volume - volume) > .0001) _songPlayer.Volume = volume;
            if (running && !_songPlaying)
            {
                _songPlayer.Play();
                _songPlaying = true;
            }
        }
        catch (Exception ex) { ReleaseSong(); Status("配乐预览失败，" + ex.Message, true); }
    }

    private void SongOpened(MediaPlayer sender, object args) => _ui.TryEnqueue(() =>
    {
        if (_disposed || sender != _songPlayer) return;
        _songReady = true;
        SyncMusic();
    });

    private void SongFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        var message = args.ErrorMessage;
        _ui.TryEnqueue(() =>
        {
            if (_disposed || sender != _songPlayer) return;
            ReleaseSong();
            Status("配乐预览失败，" + message, true);
        });
    }

    private void ReleaseSong()
    {
        _songReady = _songPlaying = false;
        if (_songPlayer != null)
        {
            _songPlayer.MediaOpened -= SongOpened;
            _songPlayer.MediaFailed -= SongFailed;
            _songPlayer.Dispose();
            _songPlayer = null;
        }
        _songSource?.Dispose();
        _songSource = null;
    }

    private void CloseMusic()
    {
        _waveCancel?.Cancel();
        ReleaseSong();
    }
}
