using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DogSC.Core;

/// <summary>One editor session, one current-user pipe, no addressable files or remote listeners.</summary>
public sealed class AssistantBridge : IDisposable
{
    public string Session { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private readonly Func<CancellationToken, Task<AssistantSnapshot>> _capture;
    private readonly Func<AssistantPlan, CancellationToken, Task<bool>> _stage;
    private readonly CancellationTokenSource _stop = new();
    private readonly NamedPipeServerStream _server;
    private readonly Task _running;
    private AssistantSnapshot? _last;
    internal bool ApplyOnCompletion { get; init; }
    private bool _disposed;

    public IDisposable ShareWithLocalClients() => AssistantProtocol.Share(Session);

    public AssistantBridge(Func<CancellationToken, Task<AssistantSnapshot>> getSnapshot,
        Func<AssistantPlan, CancellationToken, Task<bool>> stage)
    {
        _capture = getSnapshot;
        _stage = stage;
        _server = new NamedPipeServerStream(AssistantProtocol.PipeName(Session), PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous |
            PipeOptions.FirstPipeInstance);
        _running = Task.Run(() => ListenAsync(_stop.Token));
    }

    private async Task ListenAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await _server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var token = timeout.Token;
                object reply;
                try
                {
                    using var message = await AssistantProtocol.ReadAsync(_server, token).ConfigureAwait(false);
                    reply = await HandleAsync(message.RootElement, token).ConfigureAwait(false);
                }
                catch (InvalidDataException ex) { reply = new { error = ex.Message }; }
                catch (Exception) when (!token.IsCancellationRequested) { reply = new { error = "请求无效或编辑器暂时不可用。" }; }
                await AssistantProtocol.WriteAsync(_server, reply, token).ConfigureAwait(false);
                // Let the client consume the response before Disconnect discards queued bytes.
                await _server.ReadAsync(new byte[1], token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
            { /* A cancelled or disconnected client must not close the editor's session. */ }
            finally
            {
                try { if (_server.IsConnected) _server.Disconnect(); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            }
        }
    }

    private async Task<object> HandleAsync(JsonElement request, CancellationToken token)
    {
        string provided = request.GetProperty("session").GetString() ?? "";
        if (provided.Length != Session.Length || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(Session), Encoding.ASCII.GetBytes(provided)))
            throw new InvalidDataException("会话已失效。");
        var args = request.GetProperty("arguments");
        if (args.ValueKind != JsonValueKind.Object) throw new InvalidDataException("无效的工具参数。");
        switch (request.GetProperty("name").GetString())
        {
            case AssistantProtocol.Read:
                if (args.EnumerateObject().Any()) throw new InvalidDataException("读取无需参数。");
                _last = await _capture(token).WaitAsync(token).ConfigureAwait(false);
                return new { revision = _last.Revision, timeline = _last.Timeline() };
            case AssistantProtocol.Propose:
                if (_last == null || !args.TryGetProperty("revision", out var revision) ||
                    revision.GetString() != _last.Revision)
                    throw new InvalidDataException("请重新读取当前时间线。");
                var plan = AssistantPlan.Parse(_last, args, false, "MCP 建议");
                if (!plan.HasChanges) throw new InvalidDataException("没有可供确认的修改。");
                var current = await _capture(token).WaitAsync(token).ConfigureAwait(false);
                if (!current.SameEdit(_last) || !await _stage(plan, token).WaitAsync(token).ConfigureAwait(false))
                    throw new InvalidDataException("工程已修改或正忙，请重新读取时间线。");
                _last = null;
                return new { staged = true, applied = false, message = ApplyOnCompletion
                    ? "本轮修改已暂存，正常结束后由编辑器一次应用。请结束本轮。"
                    : "等待用户在编辑器预览并确认。" };
            default: throw new InvalidDataException("不支持的工具。");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _server.Dispose();
        _ = _running.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
