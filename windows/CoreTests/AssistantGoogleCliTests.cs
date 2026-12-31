using System.Text.Json;
using DogSC.Core;

internal static class AssistantGoogleCliTests
{
    public static void Run()
    {
        const string prompt = "/help\n只保留前五秒 😀 @C:\\录屏\\subtitle.txt\n{\"event\":\"user\"}";
        const string answer = """{"edits":[{"end":5}]}""";
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("Google CLI: " + message);
        }
        static void Reject(Action call)
        {
            try { call(); }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                Check(!ex.Message.Contains("secret-marker"), "raw error leaked");
                return;
            }
            throw new Exception("Google CLI: expected failure");
        }

        var agy = new AssistantTool(AssistantProvider.Antigravity, null, null, null, AssistantLogin.Unknown);
        var gemini = agy with { Provider = AssistantProvider.Gemini };
        foreach (var tool in new[] { agy, gemini })
        {
            var (args, input) = AssistantCli.GoogleRequest(tool.Provider, prompt, "test-model");
            string Arg(string flag)
            {
                var i = args.IndexOf(flag);
                Check(i >= 0 && i + 1 < args.Count, flag);
                return args[i + 1];
            }
            Check(!args.Any(a => a.Contains("subtitle.txt") || a.Contains("只保留")), "user input on argv");
            Check(Arg("--model") == "test-model" &&
                !AssistantCli.GoogleRequest(tool.Provider, prompt, null).Arguments.Contains("--model"), "model override");
            string text = input;
            if (tool == agy)
            {
                Check(Arg("--mode") == "plan" && args.Contains("--disable-slash-commands") && args.Contains("--no-server") &&
                    Arg("--input-format") == "stream-json" && Arg("--output-format") == "stream-json", "agy flags");
                using var settings = JsonDocument.Parse(Arg("--settings"));
                var deny = settings.RootElement.GetProperty("permissions").GetProperty("deny").EnumerateArray()
                    .Select(x => x.GetString()).ToHashSet();
                foreach (var name in new[] { "read_file", "write_file", "command", "mcp", "read_url", "execute_url", "download_url" })
                    Check(deny.Contains(name + "(*)"), name);
                Check(input.Count(c => c == '\n') == 1 && input.EndsWith('\n'), "exactly one agy prompt");
                using var ev = JsonDocument.Parse(input);
                Check(ev.RootElement.GetProperty("event").GetString() == "user", "agy user event");
                text = ev.RootElement.GetProperty("message").GetProperty("content").GetString()!;
            }
            else
            {
                Check(Arg("--approval-mode") == "plan" && Arg("--output-format") == "json" &&
                    Arg("--extensions") == Arg("--allowed-mcp-server-names") &&
                    Arg("--policy") == Arg("--admin-policy") &&
                    AssistantCli.GeminiPolicy.Contains("toolName = \"*\"") &&
                    AssistantCli.GeminiPolicy.Contains("decision = \"deny\""), "Gemini policy");
            }
            Check(!text.StartsWith('/') && !text.Contains('@'), "CLI expansions");
            using var request = JsonDocument.Parse(text[(text.IndexOf('\n') + 1)..]);
            Check(request.RootElement.GetProperty("request").GetString() == prompt, "stdin fidelity");
        }

        var success = JsonSerializer.Serialize(new { @event = "result", result = new { status = "SUCCESS", response = answer } });
        var partial = "{\"event\":\"init\"}\r\n{\"event\":\"step_update\",\"step_update\":{\"text_delta\":\"ignore\"}}\n";
        Check(AssistantCli.GoogleResponse(agy, partial + success) == answer, "final agy answer");
        Check(AssistantCli.GoogleResponse(gemini, JsonSerializer.Serialize(new { response = answer })) == answer,
            "final Gemini answer");
        Reject(() => AssistantCli.GoogleResponse(agy, partial));
        Reject(() => AssistantCli.GoogleResponse(agy, success + "\n" + success));
        Reject(() => AssistantCli.GoogleResponse(agy, success.Replace("SUCCESS", "ERROR")));
        Reject(() => AssistantCli.GoogleResponse(gemini, """{"response":"bad","error":{"message":"secret-marker"}}"""));
        Reject(() => AssistantCli.GoogleResponse(gemini, """{"response":"  "}"""));
        var home = Directory.CreateTempSubdirectory("DogSC-cli-check-");
        try
        {
            AssistantCli.CheckAntigravityConfig(home.FullName);
            var config = home.CreateSubdirectory(".gemini/config");
            var mcp = Path.Combine(config.FullName, "mcp_config.json");
            foreach (var invalid in new[] {
                "", "{}", "[]", """{"mcpServers":""", """{"mcpServers":null}""", """{"mcpServers":[]}""",
                """{"mcpServers":{},}""", """{"mcpServers":{},"extra":false}""",
                """{"mcpServers":{},"mcpServers":{}}""",
                """{"mcpServers":{"dogsc":{"command":"secret-marker"}},"mcpServers":{}}""",
                """{"mcpServers":{"other":{"command":"secret-marker"}}}"""
            })
            {
                File.WriteAllText(mcp, invalid);
                Reject(() => AssistantCli.CheckAntigravityConfig(home.FullName));
            }
            File.WriteAllText(mcp, """{"mcpServers":{}}""");
            AssistantCli.CheckAntigravityConfig(home.FullName);
            File.WriteAllText(mcp, "{\r\n  \"mcpServers\": { }\r\n}", new System.Text.UTF8Encoding(true));
            AssistantCli.CheckAntigravityConfig(home.FullName);
            File.WriteAllText(Path.Combine(config.FullName, "hooks.json"), "{}");
            Reject(() => AssistantCli.CheckAntigravityConfig(home.FullName));
        }
        finally { home.Delete(true); }
    }
}
