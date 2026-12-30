using System.Diagnostics;
using System.Runtime.InteropServices;
using ScreenRecorderLib;

internal static class CropTest
{
    [DllImport("user32")] static extern nint MonitorFromWindow(nint hwnd, uint flags);

    // Use the regular region configuration, but replace the display source with
    // the test pattern BEFORE creating a recorder. No desktop pixels are read.
    public static async Task Verify(nint hwnd, string ffmpeg, int left=280)
    {
        var screen=Screen.FromHandle(hwnd).Bounds;
        string video=Path.Combine(AppContext.BaseDirectory,$"crop-{Guid.NewGuid():N}.mp4");
        var options=RecorderOptions.Default;
        var request=new DogSC.Capture.CaptureRequest(DogSC.Capture.CaptureKind.Region,0,
            MonitorFromWindow(hwnd,2), screen.X+left, screen.Y+61, 240, 100, false,false,video,ffmpeg);
        DogSC.Capture.CaptureSource.Configure(request,options);
        options.SourceOptions.RecordingSources.Clear();
        options.SourceOptions.RecordingSources.Add(new WindowRecordingSource(hwnd){IsCursorCaptureEnabled=false});
        if(options.SourceOptions.RecordingSources.Count!=1)throw new Exception("Target must be the test window.");
        options.MouseOptions.IsMousePointerEnabled=false;
        options.AudioOptions.IsAudioEnabled=false;
        options.VideoEncoderOptions.IsHardwareEncodingEnabled=false;
        using(var recorder=Recorder.CreateRecorder(options))
        {
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            recorder.OnRecordingComplete+=(_,_)=>done.TrySetResult();
            recorder.OnRecordingFailed+=(_,e)=>done.TrySetException(new Exception(e.Error));
            recorder.Record(video);
            await Task.Delay(2100);
            recorder.Stop();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        var cmd=new ProcessStartInfo(ffmpeg){
            CreateNoWindow=true, UseShellExecute=false,RedirectStandardOutput=true,
            ArgumentList={"-nostdin","-loglevel","error","-i",video,"-frames:v","1","-pix_fmt","rgb24","-f","rawvideo","pipe:1"}
        };
        using var proc=Process.Start(cmd)!;
        using var pixels=new MemoryStream();
        await proc.StandardOutput.BaseStream.CopyToAsync(pixels);
        await proc.WaitForExitAsync();
        if(proc.ExitCode!=0 || pixels.Length!=240*100*3)throw new Exception("Expected 240x100");
        // Left half of the source window is coral, right half navy. The boundary
        // appears at x=320-left in the cropped output, not at its midpoint.
        var data=pixels.ToArray();
        int red=Enumerable.Range(0,240).Count(x=>data[3*(50*240+x)]>180);
        if(Math.Abs(red-(320-left))>1)throw new Exception($"Incorrect region: {red} coral pixels. See {video}");
        Console.WriteLine($"PASS cropped 240x100, boundary at {red} pixels. {video}");
    }
}
