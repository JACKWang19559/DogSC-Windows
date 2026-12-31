using System.Text.Json;
using DogSC.Core;

internal static class AssistantCliTests
{
    private static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception("CLI test failed: " + test);
    }

    internal static async Task RunAsync(AssistantSnapshot snapshot, string dir)
    {
        var exe = Path.ChangeExtension(typeof(AssistantCliTests).Assembly.Location, ".exe");
        var codex = new AssistantTool(AssistantProvider.Codex, exe, null, null, AssistantLogin.SignedIn);
        var claude = codex with { Provider = AssistantProvider.Claude };
        var hints = "剪掉重复句 & %PATH% \"你好\" \n$(echo ignored)";
        var (_, data) = AssistantService.Prompt(snapshot, hints, false);
        Check(!data.Contains("sensitive-dogsc-test") && !data.Contains(dir), "no local paths");
        var args = AssistantCli.Arguments(codex.Provider, "gpt-test", "medium");
        Check(args.Contains("read-only") && args.Contains("--ignore-user-config") && args[^1] == "-" &&
            args.Contains("model_reasoning_effort=\"medium\"") && args.Contains("gpt-test"), "Codex args");
        foreach (var effort in new[] { "max", "ultra", "persistent" })
            Check(AssistantCli.Arguments(codex.Provider, "gpt-test", effort)
                    .Contains($"model_reasoning_effort=\"{effort}\""), "Codex effort " + effort);
        Check(!AssistantCli.Arguments(codex.Provider, "gpt-test", null)
                .Any(s => s.StartsWith("model_reasoning_effort=")) &&
            codex.CompatibleEffort("gpt-test", "ultra") == null, "unspecified capability uses the model default");
        Check(claude.EffortLevels("sonnet") is [null, "low", "medium", "high", "xhigh", "max"] &&
            claude.CompatibleEffort("sonnet", "ultra") == null, "Claude options remain independent");
        try { AssistantCli.Arguments(codex.Provider, "gpt-test", "unknown"); throw new Exception("invalid effort accepted"); }
        catch (ArgumentException) { }
        var ca = AssistantCli.Arguments(claude.Provider, "sonnet", "high");
        Check(ca.Contains("--strict-mcp-config") && ca[ca.IndexOf("--tools") + 1] == "" &&
            ca.Contains("--no-session-persistence") && ca.Contains("high"), "Claude args");

        var json = """{"cuts":[{"start":3,"end":4}],"changes":[]}""";
        var result = JsonSerializer.Serialize(new { type="item.completed", item=new { type="agent_message", text=json }});
        var reply = AssistantCli.ExtractReply(codex, "{\"type\":\"thread.started\"}\n" + result + "\n{\"type\":\"turn.completed\"}");
        Check(AssistantService.ParseReply(snapshot, reply, false, "test").Cuts.Count == 1, "Codex JSONL");
        reply = AssistantCli.ExtractReply(claude, JsonSerializer.Serialize(new { result=json, is_error=false }));
        Check(reply == json, "Claude JSON");
        try { AssistantCli.ExtractReply(claude, """{"is_error":true,"result":"private echo"}"""); throw new Exception("error accepted"); }
        catch (IOException ex) { Check(!ex.Message.Contains("private echo"), "redact diagnostics"); }
        foreach (var login in new[] { AssistantLogin.ApiKey, AssistantLogin.Missing, AssistantLogin.SignedOut })
            Check(!(codex with { Login = login }).CanSend, "unavailable provider");
        try { await AssistantCli.RequestAsync(snapshot, hints, codex, "--unsafe", null, false, default); throw new Exception("invalid model"); }
        catch (ArgumentException) { }
        var echo = await AssistantCli.RunAsync(codex, ["--cli-echo"], data, dir, TimeSpan.FromSeconds(10), default);
        Check(echo.ExitCode == 0 && echo.Output == data && echo.Error == "", "UTF-8 stdin");
        try { await AssistantCli.RunAsync(codex, ["--cli-wait"], null, dir, TimeSpan.FromMilliseconds(400), default); throw new Exception("timeout"); }
        catch (TimeoutException) { }
        using var cancel = new CancellationTokenSource(400);
        try { await AssistantCli.RunAsync(codex, ["--cli-wait"], null, dir, TimeSpan.FromSeconds(8), cancel.Token); throw new Exception("cancel"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    // The standard suite never contacts a model. Only this explicit command consumes account quota.
    internal static async Task ProbeAsync(bool live)
    {
        var tools = await AssistantCli.DetectAsync();
        foreach (var tool in tools)
            Console.WriteLine($"{tool.Name} {tool.Version} {tool.Login} models={tool.Models?.Count ?? 0}");
        if (!live) return;
        var codex = tools.Single(t => t.Provider == AssistantProvider.Codex && t.Login == AssistantLogin.SignedIn);
        var dir = Directory.CreateTempSubdirectory("DogSC-synthetic-");
        try
        {
            var video = Path.Combine(dir.FullName, "synthetic.mp4");
            await File.WriteAllBytesAsync(video, []);
            var project = Project.Create(Path.Combine(dir.FullName, "project.json"), video, 6, 320, 180, false, []);
            project.SetCaptions([new(0, 2, "今天我们去公园。"), new(2, 4, "今天我们去公园。")]);
            var snapshot = AssistantSnapshot.Capture(project);
            var plan = await AssistantCli.RequestAsync(snapshot, "这两句字幕完全相同。只剪掉重复的第二句对应的 2 到 4 秒，保留其他全部内容，不修改字幕。", codex, null, null, false, default);
            Check(plan.Cuts is [{ Start: 2, End: 4 }] && snapshot.Matches(project), "one valid proposal, no implicit edits");
            Check(plan.Apply(project) && project.TimelineDuration == 4, "apply to synthetic project");
            Check(project.Undo() && project.TimelineDuration == 6, "undo");
            Console.WriteLine("PASS live Codex: 2-4s proposed, preview unchanged, applied and undone");
        }
        finally { dir.Delete(true); }
    }
}
