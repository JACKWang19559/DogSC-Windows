using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DogSC.Core;

public enum AssistantProvider { Codex, Claude, Gemini, Antigravity }
public enum AssistantLogin { Missing, Unknown, SignedIn, SignedOut, ApiKey }

public sealed record AssistantTool(AssistantProvider Provider, string? Executable, string? Script,
    string? Version, AssistantLogin Login, IReadOnlyList<string>? Models = null)
{
    public string Name => Provider switch
    {
        AssistantProvider.Codex => "Codex",
        AssistantProvider.Claude => "Claude Code",
        AssistantProvider.Gemini => "Gemini CLI",
        AssistantProvider.Antigravity => "Antigravity CLI",
        _ => throw new ArgumentOutOfRangeException()
    };
    public bool CanSend => Executable != null && Login is AssistantLogin.SignedIn or AssistantLogin.Unknown;

    internal IReadOnlyDictionary<string, IReadOnlyList<string>>? ModelEfforts { get; init; }
    internal static readonly string[] CodexEfforts = ["low", "medium", "high", "xhigh", "max", "ultra", "persistent"];

    public IReadOnlyList<string?> EffortLevels(string? model)
    {
        if (Provider == AssistantProvider.Claude) return [null, "low", "medium", "high", "xhigh", "max"];
        if (Provider != AssistantProvider.Codex || ModelEfforts is not { Count: > 0 } catalog) return [null];
        // Without an explicit model, only offer levels advertised by every visible model.
        if (string.IsNullOrWhiteSpace(model))
            return [null, .. CodexEfforts.Where(level => catalog.Values.All(supported => supported.Contains(level)))];
        return catalog.TryGetValue(model, out var levels) ? [null, .. levels] : [null];
    }

    public string? CompatibleEffort(string? model, string? effort) =>
        effort != null && EffortLevels(model).Contains(effort) ? effort : null;
}

public static partial class AssistantCli
{
    // Run the selected installed program directly. User text is never part of a shell command,
    // filename, or process argument. The provider retains control of its own authentication.
    internal static Task<(int ExitCode, string Output, string Error)> RunAsync(
        AssistantTool tool, IEnumerable<string> args, string? input, string workDir,
        TimeSpan timeout, CancellationToken token) =>
        RunProcessAsync(tool, args, input, workDir, timeout, token, null);

    private static async Task<(int ExitCode, string Output, string Error)> RunProcessAsync(
        AssistantTool tool, IEnumerable<string> args, string? input, string workDir,
        TimeSpan timeout, CancellationToken token, string? turn)
    {
        token.ThrowIfCancellationRequested();
        if (tool.Executable is null || !Path.IsPathFullyQualified(tool.Executable) ||
            !File.Exists(tool.Executable) || (tool.Script is { } script &&
            (!Path.IsPathFullyQualified(script) || !File.Exists(script))))
            throw new IOException($"找不到 {tool.Name}，请重新检测。");
        var start = new ProcessStartInfo(tool.Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (tool.Script != null) start.ArgumentList.Add(tool.Script);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        // Avoid accidental pay-per-token fallback or inheritance of a parent agent's session.
        foreach (var key in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "ANTHROPIC_API_KEY",
            "ANTHROPIC_AUTH_TOKEN", "GEMINI_API_KEY", "GOOGLE_API_KEY", "GOOGLE_GENAI_USE_VERTEXAI",
            "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CODEX_THREAD_ID",
            "OPENAI_BASE_URL", "ANTHROPIC_BASE_URL", "GOOGLE_GEMINI_BASE_URL", "NODE_OPTIONS" })
            start.Environment.Remove(key);
        start.Environment.Remove("DOGSC_MCP_SESSION");
        if (turn != null) start.Environment["DOGSC_MCP_SESSION"] = turn;
        start.Environment["NO_COLOR"] = "1";
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        { throw new IOException($"无法启动 {tool.Name}，请检查是否已正确安装。", ex); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
        }
        using var registration = limit.Token.Register(Stop);
        async Task<string> DrainAsync(StreamReader reader, int maxChars)
        {
            var text = new StringBuilder();
            var buffer = new char[8192];
            int n;
            while ((n = await reader.ReadAsync(buffer.AsMemory(), limit.Token).ConfigureAwait(false)) != 0)
            {
                if (text.Length + n > maxChars)
                {
                    Stop();
                    throw new InvalidDataException($"{tool.Name} 输出过长，请分段处理。");
                }
                text.Append(buffer, 0, n);
            }
            return text.ToString();
        }
        async Task WriteAsync()
        {
            try
            {
                if (input != null)
                    await process.StandardInput.WriteAsync(input.AsMemory(), limit.Token).ConfigureAwait(false);
            }
            catch (IOException) when (process.HasExited) { }
            finally { process.StandardInput.Close(); }
        }
        try
        {
            var output = DrainAsync(process.StandardOutput, 4 * 1024 * 1024);
            var error = DrainAsync(process.StandardError, 512 * 1024);
            await Task.WhenAll(output, error, WriteAsync(), process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            return (process.ExitCode, await output, await error);
        }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException($"{tool.Name} 响应超时，请稍后重试。");
        }
        finally { Stop(); }
    }

    internal static Exception CliFailure(AssistantTool tool, string error)
    {
        // Never surface raw stderr, authentication details, or model echoes of the project.
        bool Has(params string[] hints) => hints.Any(s => error.Contains(s, StringComparison.OrdinalIgnoreCase));
        var reason = Has("rate_limit", "rate limit", "usage limit", "quota", "429", "out of credits")
            ? "当前额度不足或请求过于频繁，请稍后再试或切换助手。"
            : Has("not logged", "login", "sign in", "unauthorized", "401", "authentication", "authenticate")
            ? "需要登录，请先在该工具中登录，再点「重新检测」。"
            : Has("unknown option", "unexpected argument", "unsupported flag", "unrecognized")
            ? "版本不支持所需参数，请更新后再试。"
            : Has("model", "effort") ? "未能使用当前模型或思考强度，请选择默认值重试。"
            : "暂时无法生成建议，请检查网络和工具登录状态。";
        return new IOException(tool.Name + " " + reason);
    }

    internal static List<string> Arguments(AssistantProvider provider, string? model, string? effort)
    {
        List<string> args;
        if (provider == AssistantProvider.Codex)
        {
            args = ["exec", "--skip-git-repo-check", "--ignore-user-config", "--ephemeral",
                "--sandbox", "read-only", "-c", "approval_policy=\"never\"", "-c", "web_search=\"disabled\"",
                "-c", "features.shell_tool=false", "-c", "features.unified_exec=false",
                "-c", "features.plugins=false", "-c", "features.apps=false", "-c", "features.view_image=false",
                "--json"];
            if (!string.IsNullOrEmpty(effort))
            {
                if (!AssistantTool.CodexEfforts.Contains(effort)) throw new ArgumentException("思考强度无效。");
                args.AddRange(["-c", $"model_reasoning_effort=\"{effort}\""]);
            }
        }
        else if (provider == AssistantProvider.Claude)
        {
            args = ["--print", "--output-format", "json", "--no-session-persistence", "--tools", "",
                "--strict-mcp-config", "--disable-slash-commands", "--setting-sources", "", "--permission-mode", "dontAsk"];
            if (!string.IsNullOrEmpty(effort))
            {
                if (effort is not ("low" or "medium" or "high" or "xhigh" or "max"))
                    throw new ArgumentException("思考强度无效。");
                args.AddRange(["--effort", effort]);
            }
        }
        else throw new ArgumentException("需要选择本机助手。");
        if (model != null) args.AddRange(["--model", model]);
        if (provider == AssistantProvider.Codex) args.Add("-");
        return args;
    }

    internal static string ExtractReply(AssistantTool tool, string output)
    {
        if (tool.Provider == AssistantProvider.Claude)
        {
            using var response = JsonDocument.Parse(output, AssistantProtocol.Strict);
            var root = response.RootElement;
            if (root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                throw CliFailure(tool, output);
            return root.GetProperty("result").GetString() ?? throw new JsonException();
        }
        string? answer = null;
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var entry = JsonDocument.Parse(line, AssistantProtocol.Strict);
            var root = entry.RootElement;
            var kind = root.GetProperty("type").GetString();
            if (kind == "turn.failed") throw CliFailure(tool, line);
            if (kind != "item.completed") continue;
            var item = root.GetProperty("item");
            if (item.GetProperty("type").GetString() == "agent_message")
                answer = item.GetProperty("text").GetString();
        }
        return answer ?? throw new JsonException();
    }

    public static async Task<AssistantPlan> RequestAsync(AssistantSnapshot snapshot, string instruction,
        AssistantTool tool, string? model, string? effort, bool translate, CancellationToken token,
        byte[]? screenshot = null, string? directEditor = null)
    {
        token.ThrowIfCancellationRequested();
        if (!tool.CanSend) throw new InvalidOperationException($"请先用账号登录 {tool.Name}，然后重新检测。");
        if (screenshot != null && (tool.Provider != AssistantProvider.Codex || screenshot.Length is 0 or > 16 * 1024 * 1024))
            throw new ArgumentException("截图仅支持 Codex，请选择不超过 16 MiB 的图片。");
        model = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        if (model != null && !Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9_./:+@-]{0,127}\z"))
            throw new ArgumentException("模型名称无效，请选择默认模型或填写模型 ID。");
        string prompt;
        if (directEditor != null)
        {
            if (translate || tool.Provider is not (AssistantProvider.Codex or AssistantProvider.Claude))
                throw new InvalidOperationException("请使用 Codex 或 Claude Code 直接剪辑，翻译请先预览。");
            if (!Path.IsPathFullyQualified(directEditor) || !File.Exists(directEditor) ||
                !Path.GetFileName(directEditor).Equals("DogSC.Mcp.exe", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("找不到本轮剪辑工具，请重新安装 DogSC。");
            if (string.IsNullOrWhiteSpace(instruction) || instruction.Length > 8192)
                throw new ArgumentException("请输入不超过 8192 个字符的剪辑要求。");
            prompt = TurnBriefing + "\n用户要求\n" + instruction;
        }
        else
        {
            var (system, task) = AssistantService.Prompt(snapshot, instruction, translate);
            prompt = system + "\n只根据以下数据作答。不要调用工具、访问文件或访问网络。\n" + task;
        }
        if (Encoding.UTF8.GetByteCount(prompt) > AssistantProtocol.Limit)
            throw new InvalidOperationException("字幕和时间线过长，请分段处理。");
        var dir = Directory.CreateTempSubdirectory("DogSC-assistant-");
        try
        {
            string reply;
            if (tool.Provider is AssistantProvider.Gemini or AssistantProvider.Antigravity)
                reply = await GoogleReplyAsync(tool, prompt, model, dir.FullName, token).ConfigureAwait(false);
            else
            {
                var args = Arguments(tool.Provider, model, tool.CompatibleEffort(model, effort));
                if (screenshot != null)
                {
                    var path = Path.Combine(dir.FullName, "screenshot.png");
                    await File.WriteAllBytesAsync(path, screenshot, token).ConfigureAwait(false);
                    args.InsertRange(args.Count - 1, ["--image", path]);
                }
                if (directEditor != null)
                    return await EditTurnAsync(snapshot, tool, args, prompt, dir.FullName, directEditor, token)
                        .ConfigureAwait(false);
                var result = await RunAsync(tool, args, prompt, dir.FullName, TimeSpan.FromMinutes(10), token)
                    .ConfigureAwait(false);
                if (result.ExitCode != 0) throw CliFailure(tool, result.Error + "\n" + result.Output);
                reply = ExtractReply(tool, result.Output);
            }
            token.ThrowIfCancellationRequested();
            return AssistantService.ParseReply(snapshot, reply, translate, tool.Name + (translate ? " 翻译" : " 建议"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new InvalidDataException($"{tool.Name} 未返回有效的剪辑建议，请重试。"); }
        finally
        {
            try { dir.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
