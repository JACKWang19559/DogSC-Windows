using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using DogSC.Core;

// Independent of capture devices: check the editor's synchronization over a long file.
internal static class SyncTest
{
    public static async Task Run(string exe)
    {
        var root=Directory.CreateTempSubdirectory("DogSC-Sync-");
        try
        {
            var input=Path.Combine(root.FullName,"video.mp4");
            var output=Path.Combine(root.FullName,"output.mp4");
            async Task<string> RunTool(params string[] args)
            {
                var start=new ProcessStartInfo(exe){CreateNoWindow=true,UseShellExecute=false,RedirectStandardError=true};
                foreach(var s in new[]{"-hide_banner","-nostdin","-nostats"}.Concat(args))start.ArgumentList.Add(s);
                using var p=Process.Start(start)!;
                var log=await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                return p.ExitCode!=0?throw new IOException(log):log;
            }
            // The first white frame and a 200 ms tone start 0.5 s into each ten-second interval.
            await RunTool("-f","lavfi","-i",
                "color=black:s=160x90:r=30:d=10,drawbox=c=white:t=fill:enable='between(t,0.5,0.7)',loop=loop=179:size=300",
                "-f","lavfi","-i",
                "sine=frequency=800:duration=0.2:sample_rate=48000,adelay=500,apad=whole_dur=10,aloop=loop=179:size=480000",
                "-t","1800","-c:v","libx264","-threads","2","-pix_fmt","yuv420p","-preset","veryfast","-c:a","aac",input);
            var project=Project.Create(Path.Combine(root.FullName,"project.json"),input,1800,160,90,true,[]);
            if(!project.Split(600) || !project.Split(610) || !project.Delete(1))throw new Exception("Cut not applied");
            project.Save();
            await Exporter.ExportAsync(Project.Load(project.ProjectFile),output,exe,null,CancellationToken.None);
            var report=await RunTool("-i",output,"-vf","blackdetect=d=0.05","-af","silencedetect=n=-34dB:d=0.05","-f","null","-");
            double[] Times(string label)=>Regex.Matches(report,label+@"\s*([\d.]+)").Select(
                m=>double.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)).ToArray();
            // FFmpeg closes any pending silence and black range at EOF.
            var sound=Times("silence_end:").Where(t=>t<project.TimelineDuration-.1).ToArray();
            var image=Times("black_end:").Where(t=>t<project.TimelineDuration-.1).ToArray();
            if(sound.Length!=179||image.Length!=179)
                throw new Exception($"Expected 179 sync points, found {image.Length} flashes and {sound.Length} tones.");
            var ms=image.Zip(sound,(v,a)=>Math.Abs(v-a)*1000).ToArray();
            Console.WriteLine($"30-minute synthetic source / ripple cut 600-610s / {ms.Length} markers. " +
                $"First {ms[0]:F3} ms, last {ms[^1]:F3} ms, max difference {ms.Max():F3} ms.");
            if(ms.Max()>100)throw new Exception("Audio and video deviated by more than 100 ms.");
        }
        finally { root.Delete(recursive:true); }
    }
}
