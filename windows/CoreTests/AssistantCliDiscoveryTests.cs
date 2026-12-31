using DogSC.Core;

internal static class AssistantCliDiscoveryTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("CLI discovery: " + message);
    }

    // Empty placeholders, injected runner and an explicit PATH prevent any local account access.
    public static void Run(string dir)
    {
        string Placeholder(string relative)
        {
            var file = Path.GetFullPath(Path.Combine(dir, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "");
            return file;
        }

        var current = Directory.CreateDirectory(Path.Combine(dir, "project")).FullName;
        Placeholder("project/codex.exe");
        Placeholder("project/tools/claude.exe");
        Placeholder("project/tools/node.exe");
        Placeholder("other/node_modules/.bin/gemini.exe");
        var prefix = Directory.CreateDirectory(Path.Combine(dir, "全局 npm")).FullName;
        Placeholder("全局 npm/codex.cmd");
        Placeholder("全局 npm/claude.ps1");
        var ignored = new[] { "", ".", "relative", current, Path.Combine(current, "tools"),
            Path.GetFullPath(Path.Combine(dir, "other/node_modules/.bin")), prefix };

        var missing = AssistantCli.DetectLocalAsync(ignored, current,
            (_, _, _, _, _, _) => throw new Exception("Unsafe CLI path")).GetAwaiter().GetResult();
        Check(missing.Count == 4 && missing.All(t => t.Login == AssistantLogin.Missing && t.Executable == null),
            "ignores current directory, project tools, relative paths, project dependencies and shell shims");

        var node = Placeholder("runtime/node.exe");
        var codex = Placeholder("全局 npm/node_modules/@openai/codex/bin/codex.js");
        var claude = Placeholder("全局 npm/node_modules/@anthropic-ai/claude-code/cli.js");
        var gemini = Placeholder("全局 npm/node_modules/@google/gemini-cli/dist/index.js");
        var agy = Placeholder("native/agy.exe");
        var paths = new[] { $"\"{prefix}\"", Path.GetDirectoryName(node)!, Path.GetDirectoryName(agy)!, prefix };
        var temporary = new List<string>();
        string codexStatus = "Logged in using ChatGPT";
        string claudeStatus = """{"loggedIn":true,"authMethod":"claude.ai","email":"private@example.invalid"}""";
        string agyHelp = "Commands:\n  models    List available models";
        bool failures = false;

        Task<(int, string, string)> Fake(AssistantTool tool, IEnumerable<string> args, string? input, string workDir,
            TimeSpan timeout, CancellationToken token)
        {
            Check(input == null && timeout.TotalSeconds is > 0 and <= 30, "no prompts and bounded probe");
            Check(!Directory.EnumerateFileSystemEntries(workDir).Any() && workDir != current, "empty working directory");
            temporary.Add(workDir);
            string command = string.Join(" ", args);
            (int, string, string) result = (tool.Provider, command) switch
            {
                (AssistantProvider.Codex, "--version") => (0, "codex-cli 0.172.0", ""),
                (AssistantProvider.Codex, "login status") => (codexStatus.StartsWith("Not ") ? 1 : 0, "", codexStatus),
                (AssistantProvider.Codex, "debug models --bundled") when failures => throw new InvalidDataException(),
                (AssistantProvider.Codex, "debug models --bundled") => (0, """
                    {"models":[{"slug":"test-one","visibility":"list","supported_reasoning_levels":[
                        {"effort":"high"},{"effort":"low"},{"effort":"medium"},{"effort":"xhigh"},
                        {"effort":"max"},{"effort":"ultra"},{"effort":"ultra"},{"effort":"other"},null,{"effort":42}]},
                    {"slug":"test-two","visibility":"hide"},
                    {"slug":"test-small","visibility":"list","supported_reasoning_levels":[
                        {"effort":"low"},{"effort":"medium"},{"effort":"high"},{"effort":"xhigh"},{"effort":"persistent"}]},
                    {"slug":"test-one","visibility":"list"},{"slug":"invalid space","visibility":"list"},
                    {"slug":"wrong","visibility":42}]}
                    """, ""),
                (AssistantProvider.Claude, "--version") => (0, "2.1.309 (Claude Code)", ""),
                (AssistantProvider.Claude, "auth status --json") when failures => throw new TimeoutException(),
                (AssistantProvider.Claude, "auth status --json") => (0, claudeStatus, ""),
                (AssistantProvider.Gemini, "--version") when failures => throw new IOException(),
                (AssistantProvider.Gemini, "--version") => (0, "0.32.1", ""),
                (AssistantProvider.Antigravity, "--version") => (0, "agy version 1.2.3", ""),
                (AssistantProvider.Antigravity, "--help") => (0, agyHelp, ""),
                (AssistantProvider.Antigravity, "models") when agyHelp.Contains("models") =>
                    (0, "", "ID\tName\nmodel-1\tDemo (Low)\nmodel-2  Demo (High)"),
                _ => throw new Exception("Unexpected probe " + command)
            };
            return Task.FromResult(result);
        }

        IReadOnlyList<AssistantTool> Detect() =>
            AssistantCli.DetectLocalAsync(paths, current, Fake).GetAwaiter().GetResult();
        var tools = Detect();
        Check(tools.Select(t => t.Provider).SequenceEqual(new[] { AssistantProvider.Codex, AssistantProvider.Claude,
            AssistantProvider.Gemini, AssistantProvider.Antigravity }), "provider order");
        Check(tools.Take(3).All(t => t.Executable == node) && tools[0].Script == codex &&
            tools[1].Script == claude && tools[2].Script == gemini, "global npm prefixes with node on another path");
        Check(tools[0] is { Login: AssistantLogin.SignedIn, Version: "0.172.0", Models: ["test-one", "test-small"] } &&
            tools[1] is { Login: AssistantLogin.SignedIn, Version: "2.1.309" }, "account and bundled models");
        Check(tools[0].EffortLevels("test-one") is [null, "low", "medium", "high", "xhigh", "max", "ultra"] &&
            tools[0].EffortLevels("test-small") is [null, "low", "medium", "high", "xhigh", "persistent"] &&
            tools[0].EffortLevels(null) is [null, "low", "medium", "high", "xhigh"] &&
            tools[0].EffortLevels("custom") is [null], "per-model levels, common defaults and custom ID");
        Check(tools[0].CompatibleEffort("test-one", "ultra") == "ultra" &&
            tools[0].CompatibleEffort("test-small", "ultra") == null &&
            tools[0].CompatibleEffort("test-small", "high") == "high" &&
            tools[0].CompatibleEffort("test-one", "persistent") == null &&
            tools[0].CompatibleEffort("test-small", null) == null, "model switch preserves compatible effort only");
        Check(tools[2].Login == AssistantLogin.Unknown && tools[3].Executable == agy &&
            tools[3] is { Script: null, Login: AssistantLogin.SignedIn, Models: ["model-1", "model-2"] },
            "Gemini version only and advertised Antigravity catalog");

        var native = Placeholder("native/codex.exe");
        codexStatus = "Logged in using an API key - private-test-value";
        claudeStatus = """{"loggedIn":true,"authMethod":"api_key"}""";
        agyHelp = "Usage: agy [prompt]";
        tools = Detect();
        Check(tools[0].Executable == native && tools[0].Script == null && tools[0].Login == AssistantLogin.ApiKey &&
            tools[1].Login == AssistantLogin.ApiKey && tools[3].Login == AssistantLogin.Unknown &&
            tools.All(t => !t.ToString().Contains("private-test-value")), "prefer exe, separate API keys, no agy prompt");
        codexStatus = "Not logged in";
        claudeStatus = """{"loggedIn":false}""";
        tools = Detect();
        Check(tools[0].Login == AssistantLogin.SignedOut && tools[1].Login == AssistantLogin.SignedOut, "signed out");
        failures = true;
        codexStatus = "Logged in using ChatGPT";
        tools = Detect();
        Check(tools[0] is { Login: AssistantLogin.SignedIn, Models: null } && tools[0].EffortLevels(null) is [null] &&
            tools[1].Login == AssistantLogin.Unknown && tools[2].Login == AssistantLogin.Missing,
            "optional catalog failure, status timeout and missing executable affect only that probe");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            AssistantCli.DetectLocalAsync(paths, current, Fake, cancelled.Token).GetAwaiter().GetResult();
            throw new Exception("Discovery ignored cancellation");
        }
        catch (OperationCanceledException) { }
        Check(temporary.All(p => !Directory.Exists(p)), "probe cleanup");
    }
}
