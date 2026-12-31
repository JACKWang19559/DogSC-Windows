using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace DogSC.Core;

// Only this wire format is shared with the standalone stdio executable. It has no project reference.
internal static class AssistantProtocol
{
    internal const string Read = "dogsc_timeline", Propose = "dogsc_propose_edit";
    internal const int Limit = 2 * 1024 * 1024;
    internal static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 24 };
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    // This opt-in rendezvous lives only as long as the shared editor is open.
    // A private editor uses its original capability-only channel instead.
    private static string ActiveName()
    {
        var test = Environment.GetEnvironmentVariable("DOGSC_MCP_TEST_ID");
        if (Guid.TryParseExact(test, "N", out var id)) return @"Local\DogSC-Test-" + id.ToString("N");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var account = System.Security.Principal.WindowsIdentity.GetCurrent();
        return @"Local\DogSC-Active-" + account.User!.Value;
    }

    internal static IDisposable Share(string session)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        _ = PipeName(session);
        var memory = MemoryMappedFile.CreateNew(ActiveName(), 32);
        try
        {
            using var data = memory.CreateViewStream(0, 32, MemoryMappedFileAccess.Write);
            data.Write(System.Text.Encoding.ASCII.GetBytes(session));
            return memory;
        }
        catch { memory.Dispose(); throw; }
    }

    internal static string ReadActiveSession()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var memory = MemoryMappedFile.OpenExisting(ActiveName(), MemoryMappedFileRights.Read);
        using var data = memory.CreateViewStream(0, 32, MemoryMappedFileAccess.Read);
        Span<byte> bytes = stackalloc byte[32];
        data.ReadExactly(bytes);
        return System.Text.Encoding.ASCII.GetString(bytes);
    }

    // The pipe name reveals only a routing prefix, never the 96-bit credential.
    internal static string PipeName(string session)
    {
        if (session.Length != 32 || !session.All(Uri.IsHexDigit)) throw new InvalidDataException("无效的会话。");
        return "DogSC-Assistant-" + session[..8];
    }

    internal static async Task WriteAsync(Stream pipe, object value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > Limit) throw new InvalidDataException("消息超过 2 MiB。");
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        await pipe.WriteAsync(length, token).ConfigureAwait(false);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
        await pipe.FlushAsync(token).ConfigureAwait(false);
    }

    internal static async Task<JsonDocument> ReadAsync(Stream pipe, CancellationToken token)
    {
        var length = new byte[4];
        await pipe.ReadExactlyAsync(length, token).ConfigureAwait(false);
        int count = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (count is < 1 or > Limit) throw new InvalidDataException("无效的消息长度。");
        var data = new byte[count];
        await pipe.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return JsonDocument.Parse(data, Strict);
    }
}
