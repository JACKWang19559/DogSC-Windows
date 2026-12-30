using System.Diagnostics;
using System.Runtime.Versioning;
using DogSC.Core;

// Optional integration suite. Requires desktop SAPI Huihui / Zira voices and the CPU speech package.
// The synthesizer is connected directly to WAV files, never to the user's speaker or microphone.
internal static class SpeechTests
{
    public static async Task RunAsync(string dir, string ffmpeg, string speechDirectory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows desktop SAPI required.");
        Directory.CreateDirectory(dir);
        var zh = Path.Combine(dir, "中文.mp4");
        var en = Path.Combine(dir, "英语.mp4");
        var silent = Path.Combine(dir, "静音.mp4");
        Speak("Huihui", "欢迎使用屏幕录制工具。现在我们来测试自动生成字幕。谢谢大家。", zh + ".wav");
        Speak("Zira", "Welcome to the screen recorder. This is a simple test of automatic subtitles. " +
            "Thank you for watching.", en + ".wav");
        foreach (var file in new[] { zh, en })
        {
            await Run("-f", "lavfi", "-i", "color=blue:s=160x96:r=30:d=12", "-i", file + ".wav",
                "-af", "adelay=500,apad=whole_dur=12", "-c:v", "libx264", "-c:a", "aac", "-ar", "48000",
                "-t", "12", file);
        }
        await Run("-f", "lavfi", "-i", "color=black:s=160x96:r=30:d=2", "-c:v", "libx264", silent);
        var project = Project.Create(Path.Combine(dir, "project.json"), zh, 12, 160, 96, true, []);
        Check(project.Append([new(en, 12, 160, 96, true, []), new(silent, 2, 160, 96, false, [])]) &&
              project.MoveClip(1, 0) && project.MoveClip(2, 1) && project.Split(10) && project.Delete(1) &&
              project.SetSpeed(0, 2) && project.Freeze(5, 1), "Speech fixture edit");
        project.Save();
        var values = new List<double>();
        var cues = await Transcription.RunAsync(project, ffmpeg, speechDirectory, "auto", false,
            new Observer(values.Add), default);
        Check(values.First() == 0 && values.Last() == 1 && values.SequenceEqual(values.Order()), "Progress");
        Check(cues.Any(c => c.End <= 5 && c.Text.Contains("screen", StringComparison.OrdinalIgnoreCase)) &&
              cues.Any(c => c.Start >= 8 && c.Text.Contains("字幕")) && !cues.Any(c => c.Start < 8 && c.End > 5) &&
              cues.Zip(cues.Skip(1)).All(pair => pair.First.End <= pair.Second.Start), "Auto language and timing");
        var chinese = Project.Create(Path.Combine(dir, "中文.json"), zh, 12, 160, 96, true, []);
        values.Clear();
        var bilingual = await Transcription.BilingualAsync(chinese, ffmpeg, speechDirectory, "zh", new Observer(values.Add), default);
        Check(values.First() == 0 && values.Last() == 1 && values.SequenceEqual(values.Order()), "Translation progress");
        Check(bilingual.Any(c => c.Text.Contains("字幕") && c.Translation.Any(char.IsAsciiLetter)),
            "Mandarin to English translation and alignment");
        Check(Transcription.AlignTranslations(cues, cues).All(c => c.Translation == ""),
            "Do not duplicate English speech in automatic mode");
        using var cancel = new CancellationTokenSource();
        try
        {
            await Transcription.RunAsync(chinese, ffmpeg, speechDirectory, "zh", false,
                new Observer(value => { if (value >= .1) cancel.CancelAfter(50); }), cancel.Token);
            throw new Exception("Cancelled speech job completed");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine($"PASS Whisper Base on Windows SAPI: {cues.Count} cues, reordered English 2x, " +
                          "silent hold + clip, Mandarin, English translation, progress and cancel");

        async Task Run(params string[] args)
        {
            var start = new ProcessStartInfo(ffmpeg) { CreateNoWindow = true, UseShellExecute = false };
            foreach (var arg in new[] { "-nostdin", "-loglevel", "error" }.Concat(args)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0, "Speech fixture encoding");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Speak(string name, string text, string path)
    {
        dynamic voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!)!;
        dynamic voices = voice.GetVoices();
        for (var i = 0; i < voices.Count; i++)
        {
            dynamic item = voices.Item(i);
            if (!((string)item.GetDescription()).Contains(name)) continue;
            voice.Voice = item;
            voice.Rate = -1;
            dynamic file = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream", true)!)!;
            file.Open(path, 3, false);
            try
            {
                voice.AudioOutputStream = file;
                voice.Speak(text, 0);
            }
            finally { file.Close(); }
            return;
        }
        throw new InvalidOperationException($"Windows desktop SAPI voice required for this test: {name}");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    private sealed class Observer(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
