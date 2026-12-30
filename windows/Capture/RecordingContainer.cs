using System.Diagnostics;

namespace DogSC.Capture;

internal static class RecordingContainer
{
    /// <summary>
    /// During capture the file is fragmented so completed fragments can survive
    /// interruption. On success rebuild a normal, seekable MP4 with no transcode.
    /// A failed remux must never remove the playable source.
    /// </summary>
    public static async Task FinalizeAsync(string movie, string ffmpeg)
    {
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;
        var staging = Path.Combine(Path.GetDirectoryName(movie)!, $".finalize-{Guid.NewGuid():N}.mp4");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(ffmpeg)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList =
                {
                    "-hide_banner", "-loglevel", "error", "-xerror", "-nostdin", "-n",
                    "-protocol_whitelist", "file", "-f", "mov", "-i", movie,
                    "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-movflags", "+faststart",
                    "-progress", "pipe:1", "-nostats", "-f", "mp4", staging
                }
            }
        };
        try
        {
            var original = new FileInfo(movie);
            var length = original.Length;
            var modified = original.LastWriteTimeUtc;
            if (!process.Start()) return;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            string report = await output.ConfigureAwait(false);
            if (process.ExitCode != 0 || !report.Split('\n').Any(line =>
                    line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line[6..], out int frames) && frames > 0))
                throw new IOException(await errors.ConfigureAwait(false));

            original.Refresh();
            if (original.Length != length || original.LastWriteTimeUtc != modified)
                throw new IOException("录屏文件已被其他程序修改。");
            File.Move(staging, movie, overwrite: true);
        }
        catch (Exception e)
        {
            Trace.TraceWarning("保留原始分片 MP4。" + e.Message);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (IOException e) { Trace.TraceWarning(e.Message); }
            catch (UnauthorizedAccessException e) { Trace.TraceWarning(e.Message); }
        }
    }
}
