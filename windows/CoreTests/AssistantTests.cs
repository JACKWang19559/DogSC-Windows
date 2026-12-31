using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DogSC.Core;

internal static class AssistantTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("Assistant: " + message);
    }

    public static async Task RunAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var video = Path.Combine(dir, "sensitive-dogsc-test.mp4");
        await File.WriteAllTextAsync(video, "must-not-be-sent");
        var p = Project.Create(Path.Combine(dir, "project.json"), video, 10, 320, 180, false, []);
        Check(p.SetCaptions([new(1, 2, "选择"), new(3, 4, "选择"), new(7, 8, "完成")]), "fixture");
        Check(AssistantSnapshot.Capture(p).Markers.Count == 0, "no implicit markers");
        double[] markerTimes = [9.999, .125, -1, 0, 10, 11, double.NaN, double.NegativeInfinity, double.PositiveInfinity];
        var snapshot = AssistantSnapshot.Capture(p, markerTimes);
        Array.Fill(markerTimes, .75);
        Check(snapshot.Markers.SequenceEqual([0d, .125, 9.999]), "sorted copy of valid timeline seconds in [0, duration)");
        AssistantCliDiscoveryTests.Run(Path.Combine(dir, "CLI 检测"));
        AssistantGoogleCliTests.Run();
        AssistantUpdateTests.Run();
        await AssistantConnectionTests.RunAsync(Path.Combine(dir, "外部连接"));
        await AssistantCliTests.RunAsync(snapshot, dir);
        var local = AssistantService.Suggest(snapshot);
        Check(local.Cuts.SequenceEqual([new CutRange(0, .75), new(3, 4), new(8.25, 10)]) &&
              p.TimelineDuration == 10, "offline dry run and retained pauses");
        Check(local.Apply(p) && p.TimelineDuration == 6.5 && p.Captions.Count == 2 && p.Captions[0].Start == .25 &&
              p.Undo() && snapshot.Matches(p), "ripple and undo");
        Check(!AssistantService.Suggest(snapshot, trimEdges: false, repeats: false).HasChanges, "no-op");
        p.ZoomScale = 2;
        try { local.Apply(p); throw new Exception("stale plan applied"); }
        catch (InvalidOperationException) { }
        Check(p.Undo(), "restore original snapshot");
        var ai = await FakeProvider(snapshot, """
            {"changes":[{"index":2,"text":"最后一步","translation":"Done"}],"cuts":[{"start":0,"end":0.5}]}
            """);
        Check(ai.Describe().Contains("完成") && ai.Describe().Contains("最后一步") && ai.Describe().Contains("Done") &&
            ai.Apply(p) && p.Captions[2].Start == 6.5 && p.Captions[2].Translation == "Done" && p.Undo(),
            "preview and single undo for cuts plus wording");
        var translate = await FakeProvider(snapshot, """
            {"changes":[{"index":0,"translation":"Select"},{"index":1,"translation":"Select"},{"index":2,"translation":"Done"}]}
            """, true);
        Check(translate.Apply(p) && p.Captions[2].Text == "完成" && p.Captions[2].Translation == "Done" &&
            p.TimelineDuration == 10 && p.Undo(), "translations preserve original");
        foreach (var bad in new[]
        {
            """{"cuts":[{"start":-1,"end":3}]}""",
            """{"cuts":[{"start":1,"end":3},{"start":2,"end":5}]}""",
            """{"cuts":[{"start":0,"end":10}]}""",
            """{"cuts":[{"start":0.001,"end":3}]}""",
            """{"cuts":[{"start":1,"end":11}]}""",
            """{"changes":[{"index":0,"text":"one"},{"index":0,"text":"two"}]}""",
            """{"changes":[{"index":3,"text":"bad"}]}""",
            """{"cuts":[],"path":"anything.mp4"}"""
        })
        {
            try { await FakeProvider(snapshot, bad); throw new Exception("invalid model proposal accepted"); }
            catch (InvalidDataException) { }
        }
        try { await FakeProvider(snapshot, """{"changes":[{"index":0,"translation":"partial"}]}""", true);
              throw new Exception("partial translation accepted"); }
        catch (InvalidDataException) { }
        Check(snapshot.Matches(p), "failed responses leave project unchanged");
        Console.WriteLine("PASS offline suggestions, local mock chat completions, translation, proposal rejection and undo");
        if (Environment.GetEnvironmentVariable("DOGSC_TEST_MCP") is { Length: > 0 } path)
        {
            await AssistantEditTurnTests.VerifyAsync(path, p);
            await TestMcp(path, p);
            var original = Environment.GetEnvironmentVariable("DOGSC_MCP_TEST_ID");
            try
            {
                Environment.SetEnvironmentVariable("DOGSC_MCP_TEST_ID", Guid.NewGuid().ToString("N"));
                await TestMcp(path, p, true);
            }
            finally { Environment.SetEnvironmentVariable("DOGSC_MCP_TEST_ID", original); }
        }
    }

    // Real HTTP framing and authorization header, but only a synthetic loopback peer.
    private static async Task<AssistantPlan> FakeProvider(AssistantSnapshot snapshot, string content, bool translate = false)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var request = AssistantService.RequestAsync(snapshot, "翻译为英文", $"http://{listener.LocalEndpoint}",
            "synthetic", "fake-dogsc-test-key", translate, stop.Token);
        using var client = await listener.AcceptTcpClientAsync(stop.Token);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.Latin1);
        Check(await reader.ReadLineAsync(stop.Token) == "POST /v1/chat/completions HTTP/1.1", "Ollama endpoint");
        int size = 0; bool auth = false;
        while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } line)
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) size = int.Parse(line.Split(':')[1]);
            if (line == "Authorization: Bearer fake-dogsc-test-key") auth = true;
        }
        var chars = new char[size];
        Check(await reader.ReadBlockAsync(chars, stop.Token) == size, "entire HTTP body");
        string body = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(chars));
        Check(auth && size > 0 && !body.Contains("sensitive-dogsc") && !body.Contains("fake-dogsc-test-key") &&
            !body.Contains("must-not-be-sent") && body.Contains("选择"), "no path, media or key in content");
        var payload = JsonSerializer.Deserialize<JsonElement>(body).GetProperty("messages")[1].GetProperty("content");
        var timeline = JsonSerializer.Deserialize<JsonElement>(payload.GetString()!).GetProperty("timeline");
        Check(timeline.GetProperty("markers").EnumerateArray().Select(t => t.GetDouble()).SequenceEqual(snapshot.Markers),
            "model receives numeric marker seconds without labels or source indices");
        string reply = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {reply.Length}\r\nConnection: close\r\n\r\n{reply}"), stop.Token);
        return await request;
    }

    private static async Task TestMcp(string path, Project project, bool active = false)
    {
        AssistantPlan? staged = null;
        using var host = new AssistantBridge(_ => Task.FromResult(AssistantSnapshot.Capture(project, [1.625])),
            (plan, _) => { staged = plan; return Task.FromResult(true); });
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        if (active) { info.ArgumentList.Add("--active"); info.Environment.Remove("DOGSC_MCP_SESSION"); }
        else info.Environment["DOGSC_MCP_SESSION"] = host.Session;
        using var process = Process.Start(info)!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var abort = stop.Token.Register(() => { if (!process.HasExited) process.Kill(); });
        int id = 0;
        async Task<JsonElement> Rpc(string method, object args)
        {
            var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method, @params = args });
            await process.StandardInput.WriteLineAsync(line);
            var result = JsonSerializer.Deserialize<JsonElement>((await process.StandardOutput.ReadLineAsync(stop.Token))!);
            Check(result.GetProperty("id").GetInt32() == id, "MCP request id");
            return result.GetProperty("result");
        }

        async Task<string> Tool(string name, object arguments, bool error = false)
        {
            var reply = await Rpc("tools/call", new { name, arguments });
            Check(reply.GetProperty("isError").GetBoolean() == error, "MCP tool result");
            return reply.GetProperty("content")[0].GetProperty("text").GetString()!;
        }

        try
        {
            await Rpc("initialize", new { protocolVersion = "2025-11-25" });
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            Check((await Rpc("tools/list", new { })).GetProperty("tools").GetArrayLength() == 2, "only two tools");
            if (active) await Tool("dogsc_timeline", new { }, true);
            using var share = active ? host.ShareWithLocalClients() : null;
            string timeline = await Tool("dogsc_timeline", new { });
            Check(!timeline.Contains("sensitive-dogsc") && !timeline.Contains(host.Session), "limited timeline");
            var read = JsonSerializer.Deserialize<JsonElement>(timeline);
            Check(read.GetProperty("timeline").GetProperty("markers").EnumerateArray().Single().GetDouble() == 1.625,
                "MCP exposes the same marker seconds");
            var revision = read.GetProperty("revision").GetString();
            var edit = new { revision, cuts = new[] { new { start = 0, end = .4 } } };
            await Tool("dogsc_propose_edit", new { revision = "stale", edit.cuts }, true);
            project.ZoomScale = 2;
            await Tool("dogsc_propose_edit", edit, true);
            Check(staged == null && project.Undo(), "no staging after timeline change");
            await Tool("dogsc_propose_edit", edit);
            Check(staged != null && staged.Cuts.Count == 1 && project.TimelineDuration == 10, "stage without apply");
            await Tool("dogsc_propose_edit", edit, true);
            share?.Dispose();
            if (active) await Tool("dogsc_timeline", new { }, true);
            host.Dispose();
            await Tool("dogsc_timeline", new { }, true);
            process.StandardInput.Close();
            await process.WaitForExitAsync(stop.Token);
            Check(process.ExitCode == 0, "stdio clean exit");
            Console.WriteLine("PASS MCP stdio initialize, tool list, guarded pipe, stale edit, pending confirmation and revocation");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
