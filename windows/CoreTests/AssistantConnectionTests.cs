using System.Text;
using System.Text.Json;
using DogSC.Core;

internal static class AssistantConnectionTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("MCP connection: " + message);
    }

    public static async Task RunAsync(string dir)
    {
        string root = Directory.CreateDirectory(Path.Combine(dir, "隔离 用户")).FullName;
        string launcher = Path.Combine(root, "DogSC Tools", "DogSC.Mcp.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
        File.WriteAllBytes(launcher, []);
        string claude = Path.Combine(root, ".claude.json");
        string codex = Path.Combine(root, ".codex", "config.toml");
        string agy = Path.Combine(root, ".gemini", "config", "mcp_config.json");
        string open = Path.Combine(root, ".config", "opencode", "opencode.jsonc");
        int calls = 0;
        const string toml = "[projects.'C:\\Users\\Example\\DogSC-Windows']\ntrust_level = 'trusted'\n" +
            "[mcp_servers.dogsc-helper]\ncommand = 'other'\n";
        const string claudeStart = """{"theme":"unchanged","mcpServers":{"sibling":{"command":"other"}}}""";

        Task Simulate(AssistantClient client, string[] args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            bool add = args[1] == "add";
            var expected = new List<string> { "mcp", add ? "add" : "remove" };
            if (client == AssistantClient.Claude) expected.AddRange(["--scope", "user"]);
            expected.Add("dogsc");
            if (add) expected.AddRange(["--", launcher, "--active"]);
            Check(args.SequenceEqual(expected), "scope, server name and exact launcher arguments");
            if (client == AssistantClient.Claude)
            {
                var entry = new { type = "stdio", command = launcher, args = new[] { "--active" }, env = new { } };
                File.WriteAllText(claude, add ? claudeStart.Replace("\"sibling\":",
                    "\"dogsc\":" + JsonSerializer.Serialize(entry) + ",\"sibling\":") : claudeStart);
            }
            else
            {
                Check(client == AssistantClient.Codex, "only Codex and Claude use a CLI");
                File.WriteAllText(codex, add ? toml + "[mcp_servers.dogsc]\ncommand = " +
                    JsonSerializer.Serialize(launcher) + "\nargs = [\"--active\"]\n" : toml);
            }
            return Task.CompletedTask;
        }

        var connections = new AssistantConnections(launcher, root) { ClientCommand = Simulate };
        Check(Enum.GetValues<AssistantClient>().All(c => !connections.IsConnected(c) && !connections.HasSkill(c)) && calls == 0 &&
            Directory.GetDirectories(root).Length == 1, "read-only initial status");
        File.WriteAllText(claude, claudeStart);
        Directory.CreateDirectory(Path.GetDirectoryName(codex)!);
        File.WriteAllText(codex, toml);
        Directory.CreateDirectory(Path.GetDirectoryName(open)!);
        const string jsonc = "{\r\n // a comment, with commas\r\n \"mcp\": { /* keep */ \"sibling\": " +
            "{\"type\":\"remote\", \"url\":\"https://example.invalid\"}, }, \"name\":\"配置\", \r\n}";
        File.WriteAllText(open, jsonc, new UTF8Encoding(true));
        var original = File.ReadAllBytes(open);
        foreach (var client in Enum.GetValues<AssistantClient>())
        {
            string? folder = client switch
            {
                AssistantClient.Claude => ".claude",
                AssistantClient.Codex => ".codex",
                AssistantClient.Antigravity => ".gemini/antigravity-cli",
                _ => null
            };
            var skill = Path.Combine(root, folder ?? ".config/opencode", "skills", "dogsc-editor", "SKILL.md");
            await connections.SetConnectedAsync(client, true);
            var reopened = new AssistantConnections(launcher, root);
            Check(reopened.IsConnected(client), "persisted " + client);
            Check(reopened.SupportsSkill(client) == (folder != null) && reopened.HasSkill(client) == (folder != null) &&
                File.Exists(skill) == (folder != null), "client-specific skill " + client);
            if (folder != null)
            {
                var instructions = File.ReadAllText(skill);
                Check(instructions.StartsWith("---\nname: dogsc-editor\n") && instructions.Contains("dogsc_timeline") &&
                    instructions.Contains("dogsc_propose_edit") && instructions.Contains("应用建议") &&
                    !instructions.Contains(root) && !instructions.Contains("DOGSC_MCP_SESSION"), "Windows skill content");
            }
            await connections.SetConnectedAsync(client, true);
            if (client is AssistantClient.OpenCode or AssistantClient.Antigravity)
            {
                var text = File.ReadAllText(client == AssistantClient.OpenCode ? open : agy);
                Check(text.Contains("--active") && !text.Contains("DOGSC_MCP_SESSION") && !text.Contains("\"env\""),
                    "persistent launcher only");
            }
            await connections.SetConnectedAsync(client, false);
            Check(!connections.IsConnected(client) && !File.Exists(skill), "removed " + client);
            await connections.SetConnectedAsync(client, false);
        }
        Check(calls == 4 && File.ReadAllText(codex) == toml && File.ReadAllText(claude) == claudeStart,
            "idempotence and unrelated client settings");
        Check(original.SequenceEqual(File.ReadAllBytes(open)) && !File.Exists(Path.ChangeExtension(open, ".json")),
            "JSONC comments, BOM, commas and other servers preserved byte for byte");
        using (var after = JsonDocument.Parse(File.ReadAllText(agy)))
            Check(!after.RootElement.GetProperty("mcpServers").EnumerateObject().Any(), "clean empty server list");

        async Task Reject(AssistantClient client, string file, string text)
        {
            File.WriteAllText(file, text);
            Check(!connections.IsConnected(client), "foreign registration");
            foreach (bool add in new[] { true, false })
            {
                try
                {
                    await connections.SetConnectedAsync(client, add);
                    throw new Exception("Unrecognized entry modified");
                }
                catch (IOException) { }
                Check(File.ReadAllText(file) == text && calls == 4, "no side effects on conflict");
            }
        }
        await Reject(AssistantClient.Codex, codex, "[mcp_servers.'dogsc']\ncommand = 'other'\nargs = ['--active']");
        await Reject(AssistantClient.Codex, codex, "[mcp_servers]\ndogsc = { command = 'other' }");
        await Reject(AssistantClient.Claude, claude, """{"mcpServers":{"dogsc":{"type":"http","url":"other"}}}""");
        await Reject(AssistantClient.Antigravity, agy, JsonSerializer.Serialize(new { mcpServers = new
            { dogsc = new { command = launcher, args = new[] { "--active", "--other" } } } }));
        await Reject(AssistantClient.OpenCode, open, """{"mcp":{"dogsc":{},"dogsc":{}}}""");
        await Reject(AssistantClient.OpenCode, open, """{"mcp":broken}""");

        var old = JsonSerializer.Serialize(new { type = "local", command = new[] { launcher, "--active" } });
        File.WriteAllText(open, "{\"mcp\":{\"sibling\":{} /*,*/ , \"dogsc\":" + old + "}}");
        await connections.SetConnectedAsync(AssistantClient.OpenCode, false);
        Check(File.ReadAllText(open) == "{\"mcp\":{\"sibling\":{} /*,*/  }}", "remove last item across comment");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await connections.SetConnectedAsync(AssistantClient.OpenCode, true, cancelled.Token);
            throw new Exception("Cancellation ignored");
        }
        catch (OperationCanceledException) { }
        Check(!connections.IsConnected(AssistantClient.OpenCode) && calls == 4, "cancellation leaves config alone");
        await AssistantConnectionSkillTests.RunAsync(dir);
    }
}
