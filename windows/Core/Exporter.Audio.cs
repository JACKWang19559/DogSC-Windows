using System.Text;

namespace DogSC.Core;

public static partial class Exporter
{
    // Place a single local track on the finished timeline. A positive offset delays
    // the start. A negative offset skips that much of the supplied audio.
    private sealed record MusicLayer(string Path, long Skip, long Delay, long Length)
    {
        public static MusicLayer? Create(string? path, AudioMix mix, long samples)
        {
            if (path == null || mix.MusicVolume == 0) return null;
            var offset = (long)Math.Round(mix.Offset * AudioRate);
            var skip = Math.Max(0, -offset);
            var delay = Math.Max(0, offset);
            var length = Math.Min((long)Math.Round(mix.MusicDuration * AudioRate) - skip, samples - delay);
            return length > 0 ? new MusicLayer(path, skip, delay, length) : null;
        }
    }

    // Mix after the edit has been assembled. The original audio follows cuts and
    // speed changes, while continuous music crosses clip boundaries and holds.
    private static string? AddAudioMix(List<string> args, bool audio, MusicLayer? music, AudioMix mix, long samples)
    {
        if (music == null && (!audio || mix.MainVolume == 1))
        {
            return audio ? "0:a:0" : null;
        }
        var graph = new StringBuilder();
        if (music != null)
        {
            var seek = Math.Max(0, music.Skip / AudioRate - 1);
            var first = music.Skip - seek * AudioRate;
            args.AddRange(["-protocol_whitelist", "file", "-ss", Number(seek), "-f", "mov", "-i", music.Path]);
            graph.Append($"[1:a:0]aresample={AudioRate}:first_pts=0,")
                 .Append($"atrim=start_sample={first}:end_sample={first + music.Length},asetpts=N/SR/TB,")
                 .Append($"volume={Number(mix.MusicVolume)},");
            var fadeIn = Math.Min(music.Length, (long)Math.Round(mix.FadeIn * AudioRate));
            var fadeOut = Math.Min(music.Length, (long)Math.Round(mix.FadeOut * AudioRate));
            if (fadeIn > 0) graph.Append($"afade=t=in:ss=0:ns={fadeIn},");
            if (fadeOut > 0) graph.Append($"afade=t=out:ss={music.Length - fadeOut}:ns={fadeOut},");
            if (music.Delay > 0) graph.Append($"adelay={music.Delay}S:all=1,");
            graph.Append($"apad=whole_len={samples},atrim=end_sample={samples}[music];");
        }
        if (audio) graph.Append($"[0:a:0]volume={Number(mix.MainVolume)}[main];");
        if (audio && music != null)
            graph.Append("[main][music]amix=inputs=2:duration=first:normalize=0,");
        else graph.Append(audio ? "[main]" : "[music]");
        graph.Append("alimiter=limit=0.98:level=false:latency=true,")
             .Append($"apad=whole_len={samples},atrim=end_sample={samples},asetpts=N/SR/TB[mix]");
        args.AddRange(["-filter_complex_threads", "2", "-filter_complex", graph.ToString()]);
        return "[mix]";
    }
}
