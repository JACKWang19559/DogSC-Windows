using System.Diagnostics;
using System.Threading.Channels;

namespace DogSC.Capture;

/// <summary>
/// Keep the two editable sources in addition to the mixed AAC track in the MP4.
/// ScreenRecorderLib supplies signed little-endian PCM, 48 kHz, stereo, 16-bit.
/// The writer is bounded so even a stalled external encoder cannot block recording.
/// </summary>
internal sealed class AudioSidecars
{
    private readonly Channel<(byte[]? System, byte[]? Mic)> _packets =
        Channel.CreateBounded<(byte[]?, byte[]?)>(new BoundedChannelOptions(120)
        {
            SingleReader = true,
            SingleWriter = true
        });
    private readonly CancellationTokenSource _timeout = new();
    private readonly Task _write;
    private volatile bool _discard;

    public AudioSidecars(string movie, string ffmpeg)
    {
        _write = Task.Run(() => EncodeAsync(movie, ffmpeg));
    }

    public void Offer(byte[]? system, byte[]? mic)
    {
        if (_discard || (system is not { Length: > 0 } && mic is not { Length: > 0 })) return;
        if (_packets.Writer.TryWrite((system, mic))) return;
        _discard = true;
        _packets.Writer.TryComplete();
        Trace.TraceWarning("分轨编码速度不足，已保留原片中的混合音轨。");
    }

    public async Task FinishAsync(bool keep)
    {
        if (!keep) _discard = true;
        _packets.Writer.TryComplete();
        _timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await _write.ConfigureAwait(false);
        _timeout.Dispose();
    }

    private async Task EncodeAsync(string movie, string ffmpeg)
    {
        var token = _timeout.Token;
        string system = Path.ChangeExtension(movie, "system.m4a");
        string mic = Path.ChangeExtension(movie, "mic.m4a");
        string suffix = $".{Guid.NewGuid():N}.tmp.m4a";
        string systemTmp = system + suffix, micTmp = mic + suffix;
        using var encoder = new Process
        {
            StartInfo = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardError = true,
                ArgumentList =
                {
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
                    "-f", "s16le", "-ar", "48000", "-channel_layout", "quad", "-i", "pipe:0",
                    "-filter_complex", "[0:a]asplit=2[a][b];[a]pan=stereo|c0=c0|c1=c1[sys];[b]pan=stereo|c0=c2|c1=c3[mic]",
                    "-map", "[sys]", "-c:a", "aac", "-b:a", "160k", systemTmp,
                    "-map", "[mic]", "-c:a", "aac", "-b:a", "160k", micTmp
                }
            }
        };
        try
        {
            if (File.Exists(system) || File.Exists(mic)) return;
            encoder.Start();
            var errors = encoder.StandardError.ReadToEndAsync(token);
            using var kill = token.Register(() =>
            {
                try { if (!encoder.HasExited) encoder.Kill(); }
                catch (Exception error) { Trace.TraceWarning(error.Message); }
            });
            long sampleCount = 0;
            using (var input = encoder.StandardInput.BaseStream)
            {
                await foreach (var (s, m) in _packets.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    if (_discard) break;
                    // Interleave two stereo pairs, padding momentarily silent sources.
                    int count = Math.Max(s?.Length ?? 0, m?.Length ?? 0) / 4;
                    var samples = new byte[8 * count];
                    for (int i = 0; i < count; ++i)
                    {
                        if (s != null && s.Length >= i * 4 + 4) s.AsSpan(i * 4, 4).CopyTo(samples.AsSpan(i * 8));
                        if (m != null && m.Length >= i * 4 + 4) m.AsSpan(i * 4, 4).CopyTo(samples.AsSpan(i * 8 + 4));
                    }
                    await input.WriteAsync(samples, token).ConfigureAwait(false);
                    sampleCount += count;
                }
            }
            await encoder.WaitForExitAsync(token).ConfigureAwait(false);
            if (_discard || sampleCount == 0) return;
            if (encoder.ExitCode != 0) throw new IOException(await errors.ConfigureAwait(false));
            File.Move(systemTmp, system);
            File.Move(micTmp, mic);
        }
        catch (Exception error)
        {
            Trace.TraceWarning($"无法生成独立音轨，原片仍包含混音。{error.Message}");
        }
        finally
        {
            _discard = true;
            foreach (var temp in new[] { systemTmp, micTmp })
            {
                try { File.Delete(temp); }
                catch (IOException error) { Trace.TraceWarning(error.Message); }
                catch (UnauthorizedAccessException error) { Trace.TraceWarning(error.Message); }
            }
        }
    }
}
