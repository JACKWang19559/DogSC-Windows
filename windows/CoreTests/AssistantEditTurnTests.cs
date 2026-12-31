using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DogSC.Core;

// The test executable plays the CLI. Only the real local stdio server and editor pipe are used.
internal static class AssistantEditTurnTests
{
    private static void Require(bool condition, string name)
    {
        if (!condition) throw new IOException("Direct editing test: " + name);
    }

    internal static async Task VerifyAsync(string mcp, Project project)
    {
        var exe = Path.ChangeExtension(typeof(AssistantEditTurnTests).Assembly.Location, ".exe");
        foreach (var provider in new[] { AssistantProvider.Codex, AssistantProvider.Claude })
        {
            var tool = new AssistantTool(provider, exe, null, null, AssistantLogin.SignedIn);
            Task<AssistantPlan> Run(string hint) => AssistantCli.RequestAsync(AssistantSnapshot.Capture(project),
                hint, tool, null, null, false, default, directEditor: mcp);
            var original = project.TimelineDuration;
            var plan = await Run("本轮测试");
            Require(project.TimelineDuration == original, "staged until completion");
            project.ZoomScale = 2;
            try { plan.Apply(project); throw new Exception("stale edit accepted"); }
            catch (InvalidOperationException) { }
            Require(project.Undo() && plan.Apply(project), "apply validated turn");
            var after = AssistantSnapshot.Capture(project);
            Require(Math.Abs(original - project.TimelineDuration - .4) < .0001, "trim");
            project.ZoomScale = 2;
            Require(!after.Matches(project) && project.Undo() && after.Matches(project), "guard later edits");
            Require(project.Undo() && project.TimelineDuration == original && !after.Matches(project), "one undo");
            try { await Run("测试提交后失败"); throw new Exception("failed turn accepted"); }
            catch (IOException) { }
            Require(project.TimelineDuration == original, "failure left original unchanged");
            Console.WriteLine($"PASS simulated {provider} turn with real MCP, stale edit, one undo, failed CLI");
        }
    }

    internal static async Task RunFixtureAsync(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        string prompt = await Console.In.ReadToEndAsync();
        string session = Environment.GetEnvironmentVariable("DOGSC_MCP_SESSION")!;
        Require(!args.Any(a => a.Contains(session)) && !prompt.Contains(session) &&
            !prompt.Contains("sensitive-dogsc") && prompt.Contains("dogsc_timeline"), "private token");
        string path;
        bool codex = args[0] == "exec";
        if (codex)
        {
            string command = args.Single(a => a.StartsWith("mcp_servers.dogsc.command="));
            path = JsonSerializer.Deserialize<string>(command[(command.IndexOf('=') + 1)..])!;
            Require(args.Contains("mcp_servers.dogsc.args=[\"--turn\"]") &&
                args.Contains("mcp_servers.dogsc.env_vars=[\"DOGSC_MCP_SESSION\"]") &&
                args.Contains("--ignore-user-config") && args[^1] == "-", "private Codex tools");
        }
        else
        {
            var settings = args[Array.IndexOf(args, "--mcp-config") + 1];
            using var json = JsonDocument.Parse(File.ReadAllBytes(settings));
            var server = json.RootElement.GetProperty("mcpServers").GetProperty("dogsc");
            path = server.GetProperty("command").GetString()!;
            Require(server.GetProperty("args")[0].GetString() == "--turn" &&
                server.GetProperty("env").GetProperty("DOGSC_MCP_SESSION").GetString() == session &&
                args.Contains("--strict-mcp-config") && args.Contains("mcp__dogsc__dogsc_timeline") &&
                args.Contains("mcp__dogsc__dogsc_propose_edit"), "private Claude tools");
        }
        Require(string.Equals(Path.GetFullPath(path), Path.GetFullPath(
            Environment.GetEnvironmentVariable("DOGSC_TEST_MCP")!), StringComparison.OrdinalIgnoreCase), "fixture MCP path");
        var info = new ProcessStartInfo(path, "--turn") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        using var proc = Process.Start(info)!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        int id = 0;
        async Task<JsonElement> Request(string method, object arguments)
        {
            await proc.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new {jsonrpc="2.0", id=++id, method, @params=arguments}));
            var response = JsonSerializer.Deserialize<JsonElement>((await proc.StandardOutput.ReadLineAsync(stop.Token))!);
            return response.GetProperty("result");
        }
        try
        {
            var init = await Request("initialize", new { protocolVersion="2025-11-25" });
            Require(init.GetProperty("instructions").GetString()!.Contains("自动应用"), "direct mode instructions");
            await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            async Task<JsonElement> Call(string name, object arguments) =>
                await Request("tools/call", new { name, arguments });
            async Task<JsonElement> Read()
            {
                var read = await Call("dogsc_timeline", new {});
                return JsonSerializer.Deserialize<JsonElement>(read.GetProperty("content")[0].GetProperty("text").GetString()!);
            }
            var revision = (await Read()).GetProperty("revision").GetString();
            var edit = new { revision, cuts = new[] {new {start=0, end=.4}} };
            Require(!(await Call("dogsc_propose_edit", edit)).GetProperty("isError").GetBoolean(), "tool proposal");
            await Read();
            Require((await Call("dogsc_propose_edit", edit)).GetProperty("isError").GetBoolean(), "only one plan");
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(stop.Token);
            if (prompt.Contains("测试提交后失败")) { Environment.ExitCode = 2; return; }
            Console.WriteLine(codex
                ? """{"type":"item.completed","item":{"type":"agent_message","text":"完成"}}"""
                : """{"is_error":false,"result":"完成"}""");
        }
        finally { if (!proc.HasExited) proc.Kill(true); }
    }
}
