using System.Text.Encodings.Web;
using System.Text.Json;

namespace DogSC.Core;

public static partial class AssistantCli
{
    // agy applies explicit deny rules ahead of its execution mode and any saved allows.
    // https://antigravity.google/docs/permissions/?tab=cli
    private const string AntigravitySettings = """
        {"toolPermission":"request-review","allowNonWorkspaceAccess":false,"useG1Credits":false,
         "permissions":{"allow":[],"deny":["read_file(*)","write_file(*)","command(*)",
           "read_url(*)","execute_url(*)","download_url(*)","mcp(*)"]}}
        """;

    // Gemini reads this workspace configuration only from the request's scratch directory.
    // The explicit CLI policy and allowlists also apply when workspace settings are ignored.
    private const string GeminiSettings = """
        {
          "hooksConfig": {"enabled":false},
          "tools": {"core":["dogsc_no_tools"],"discoveryCommand":"","callCommand":""},
          "mcp": {"serverCommand":""},
          "admin": {"mcp":{"enabled":false},"extensions":{"enabled":false}},
          "context": {"fileName":"DOGSC_NO_CONTEXT.md"}
        }
        """;
    private const string GeminiPolicyFile = "dogsc-text-only.toml";
    internal const string GeminiPolicy = """
        [[rule]]
        toolName = "*"
        decision = "deny"
        priority = 999
        """;

    internal static async Task<string> GoogleReplyAsync(AssistantTool tool, string prompt, string? model,
        string workDir, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (tool.Provider == AssistantProvider.Antigravity)
            CheckAntigravityConfig(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        else if (tool.Provider == AssistantProvider.Gemini)
        {
            var config = Directory.CreateDirectory(Path.Combine(workDir, ".gemini"));
            await File.WriteAllTextAsync(Path.Combine(config.FullName, "settings.json"), GeminiSettings, token)
                .ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(workDir, GeminiPolicyFile), GeminiPolicy, token)
                .ConfigureAwait(false);
        }

        var (arguments, input) = GoogleRequest(tool.Provider, prompt, model);
        var result = await RunAsync(tool, arguments, input, workDir, TimeSpan.FromMinutes(10), token)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.ExitCode != 0) throw CliFailure(tool, result.Error + "\n" + result.Output);
        return GoogleResponse(tool, result.Output);
    }

    // agy cannot suppress global servers and hooks per request. Disconnecting DogSC
    // leaves an empty mcpServers object; allow only that exact shape or no file.
    private static bool NoAntigravityServers(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length is 0 or > 4096) return false;
            using var json = JsonDocument.Parse(file);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return false;
            var fields = json.RootElement.EnumerateObject();
            return fields.MoveNext() && fields.Current.NameEquals("mcpServers") &&
                fields.Current.Value.ValueKind == JsonValueKind.Object &&
                !fields.Current.Value.EnumerateObject().Any() && !fields.MoveNext();
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    internal static void CheckAntigravityConfig(string home)
    {
        if (string.IsNullOrWhiteSpace(home)) throw new IOException("无法确认 Antigravity CLI 的配置目录。");
        var config = Path.Combine(home, ".gemini", "config");
        var plugins = Path.Combine(config, "plugins");
        if (!NoAntigravityServers(Path.Combine(config, "mcp_config.json")) || File.Exists(Path.Combine(config, "hooks.json")) ||
            (Directory.Exists(plugins) && Directory.EnumerateFileSystemEntries(plugins).Any()))
            throw new IOException("Antigravity CLI 存在全局 MCP、钩子或插件配置。无法隔离这些工具，请切换助手。");
    }

    internal static (List<string> Arguments, string Input) GoogleRequest(
        AssistantProvider provider, string prompt, string? model)
    {
        // Encode the request as data: a leading slash cannot become a command, and
        // @path expansion cannot read a file before the model's tool policy runs.
        var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var request = JsonSerializer.Serialize(new { request = prompt }, json).Replace("@", "\\u0040");
        var text = "仅按以下 JSON 中的 request 返回剪辑建议 JSON，不要调用工具。\n" + request;
        List<string> args;
        string input;
        if (provider == AssistantProvider.Antigravity)
        {
            // One user event, followed by EOF. agy emits a terminal result event.
            // https://antigravity.google/docs/cli/headless/
            args = ["--no-server", "--mode", "plan", "--disable-slash-commands",
                "--settings", AntigravitySettings, "--input-format", "stream-json", "--output-format", "stream-json"];
            input = JsonSerializer.Serialize(new { @event = "user", message = new { content = text } }, json) + "\n";
        }
        else if (provider == AssistantProvider.Gemini)
        {
            // Empty allowlists can mean "use defaults". A fresh unmatched name selects none.
            var none = "dogsc-none-" + Guid.NewGuid().ToString("N");
            args = ["--approval-mode", "plan", "--policy", GeminiPolicyFile, "--admin-policy", GeminiPolicyFile,
                "--allowed-mcp-server-names", none, "--extensions", none,
                "--output-format", "json", "--prompt", "只输出 JSON。"];
            input = text + "\n";
        }
        else throw new ArgumentOutOfRangeException(nameof(provider));
        if (!string.IsNullOrWhiteSpace(model)) args.AddRange(["--model", model]);
        return (args, input);
    }

    internal static string GoogleResponse(AssistantTool tool, string output)
    {
        output = output.TrimStart('\uFEFF');
        if (tool.Provider == AssistantProvider.Gemini)
        {
            using var envelope = JsonDocument.Parse(output);
            return Response(envelope.RootElement);
        }
        if (tool.Provider != AssistantProvider.Antigravity) throw new ArgumentOutOfRangeException(nameof(tool));
        string? answer = null;
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            switch (root.GetProperty("event").GetString())
            {
                case "error": throw CliFailure(tool, line);
                case "result":
                    if (answer != null) throw new JsonException();
                    var result = root.GetProperty("result");
                    if (result.GetProperty("status").GetString() != "SUCCESS") throw CliFailure(tool, line);
                    answer = Response(result);
                    break;
            }
        }
        return answer ?? throw new JsonException();

        string Response(JsonElement envelope)
        {
            if (envelope.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null &&
                !(error.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(error.GetString())))
                throw CliFailure(tool, error.GetRawText());
            var value = envelope.GetProperty("response").GetString();
            return string.IsNullOrWhiteSpace(value) ? throw new JsonException() : value.Trim();
        }
    }
}
