using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

// Measure the saved pixels, not the recorder's progress clock. This also
// exercises every H.264 frame and catches a truncated or unplayable recording.
internal static class ClockVerification
{
    public static async Task<int> Check(string video,double expectedSeconds,bool stress=false)
    {
        var command=new ProcessStartInfo(Environment.GetEnvironmentVariable("DOGSC_FFMPEG")??"ffmpeg.exe")
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true, RedirectStandardOutput=true,
            ArgumentList={"-hide_banner","-nostdin","-nostats","-xerror","-threads","4","-i",video,
                "-map","0:v:0","-an","-vf",(stress?"crop=1920:100:0:400":"crop=1920:32:0:800")+
                    ",scale=24:1:flags=area,format=gray,showinfo=checksum=0",
                "-fps_mode","passthrough","-threads","1","-f","rawvideo","pipe:1"}
        };
        using var decoder=Process.Start(command)!;
        using var buffer=new MemoryStream();
        var read=decoder.StandardOutput.BaseStream.CopyToAsync(buffer);
        var timestamps=new List<double>();
        var pattern=new Regex(@"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:\s*([-0-9.eE+]+)",RegexOptions.CultureInvariant);
        while(await decoder.StandardError.ReadLineAsync() is {} line)
        {
            if(!line.Contains("pts_time:"))continue;
            var match=pattern.Match(line);
            if(match.Success) timestamps.Add(double.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture));
        }
        await read;
        await decoder.WaitForExitAsync();
        if(decoder.ExitCode!=0 || timestamps.Count<2 || buffer.Length!=timestamps.Count*24L)
            throw new InvalidDataException($"Failed to decode clock cells, frames={timestamps.Count}, bytes={buffer.Length}.");
        var pixels=buffer.GetBuffer();
        var error=new double[timestamps.Count];
        int prev=-1;
        int repeated=0;
        for(int i=0;i<timestamps.Count;i++)
        {
            int millis=0;
            for(int k=0;k<24;k++) if(pixels[i*24+k]>=128)millis|=1<<k;
            if(prev==millis)repeated++;
            prev=millis;
            error[i]=millis-timestamps[i]*1000;
        }
        var sorted=error.Select(Math.Abs).Order().ToArray();
        double elapsed=timestamps[^1]+1d/30;
        double start=error.Take(60).Average(), end=error.TakeLast(60).Average();
        Console.WriteLine(FormattableString.Invariant($"Decoded {timestamps.Count} frames, output {elapsed:F3}s, display clock {prev/1000d:F3}s, repeated codes {repeated}."));
        Console.WriteLine(FormattableString.Invariant($"Displayed time minus video PTS: first 60 avg {start:F2} ms, last 60 avg {end:F2} ms, drift {end-start:F2} ms."));
        Console.WriteLine(FormattableString.Invariant($"Absolute difference: median {sorted[sorted.Length/2]:F2} ms, p95 {sorted[(int)(sorted.Length*.95)]:F2} ms, max {sorted[^1]:F2} ms."));
        return Math.Abs(elapsed-expectedSeconds)<0.25 && Math.Abs(end-start)<100 && sorted[(int)(sorted.Length*.95)]<100 ? 0 : 1;
    }
}
