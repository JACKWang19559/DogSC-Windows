using System.Text.Json;
using DogSC.Core;

internal static class AssistantConnectionSkillTests
{
    public static async Task RunAsync(string dir)
    {
        const AssistantClient client = AssistantClient.Claude;
        static void Check(bool pass, string message)
        {
            if (!pass) throw new Exception("MCP skill: " + message);
        }
        static async Task Reject(Func<Task> change)
        {
            try { await change(); }
            catch (IOException) { return; }
            throw new Exception("MCP skill: unsafe or failed registration accepted");
        }

        var root = Directory.CreateDirectory(Path.Combine(dir, "skill-fixtures")).FullName;
        string launcher = Path.Combine(root, "DogSC.Mcp.exe");
        File.WriteAllBytes(launcher, []);
        string config = Path.Combine(root, ".claude.json");
        string skill = Path.Combine(root, ".claude", "skills", "dogsc-editor", "SKILL.md");
        string registration = JsonSerializer.Serialize(new { mcpServers = new
            { dogsc = new { command = launcher, args = new[] { "--active" } } } });
        bool fail = true;
        int calls = 0;
        var service = new AssistantConnections(launcher, root)
        {
            ClientCommand = (target, args, _) =>
            {
                calls++;
                Check(target == client, "isolated CLI");
                if (fail) throw new IOException("fixture registration failed");
                File.WriteAllText(config, args[1] == "add" ? registration : "{}");
                return Task.CompletedTask;
            }
        };

        await Reject(() => service.SetConnectedAsync(client, true));
        Check(calls == 1 && !File.Exists(skill) && !File.Exists(config), "failed CLI rolls back newly installed skill");
        File.WriteAllText(config, registration);
        await service.SetConnectedAsync(client, true);
        Check(calls == 1 && service.HasSkill(client), "repair missing skill without re-registering");
        await Reject(() => service.SetConnectedAsync(client, false));
        Check(calls == 2 && service.HasSkill(client) && service.IsConnected(client), "failed removal preserves skill");
        fail = false;
        var original = File.ReadAllBytes(skill);
        File.AppendAllText(skill, "\n本地备注");
        var modified = File.ReadAllBytes(skill);
        Check(!service.HasSkill(client), "modified skill is not managed");
        await Reject(() => service.SetConnectedAsync(client, true));
        Check(calls == 2 && service.IsConnected(client), "conflict preserves existing registration");
        await service.SetConnectedAsync(client, false);
        Check(calls == 3 && !service.IsConnected(client) && File.ReadAllBytes(skill).SequenceEqual(modified),
            "unregister without deleting the user's changes");

        // A copy of our bytes is still not the file this installation created.
        File.Move(skill, Path.Combine(root, "saved.md"));
        File.WriteAllBytes(skill, original);
        await Reject(() => service.SetConnectedAsync(client, true));
        await service.SetConnectedAsync(client, false);
        Check(calls == 3 && File.ReadAllBytes(skill).SequenceEqual(original), "same-name foreign copy untouched");

        var alternate = Directory.CreateDirectory(Path.Combine(dir, "link-fixture"));
        var outside = Directory.CreateDirectory(Path.Combine(dir, "link-target"));
        var linked = new AssistantConnections(launcher, alternate.FullName)
        {
            ClientCommand = (_, _, _) => throw new Exception("MCP skill: registration despite link")
        };
        try { Directory.CreateSymbolicLink(Path.Combine(alternate.FullName, ".claude"), outside.FullName); }
        catch (UnauthorizedAccessException) { return; } // Windows without symlink privilege
        catch (IOException ex) when ((ex.HResult & 0xffff) == 1314) { return; }
        await Reject(() => linked.SetConnectedAsync(client, true));
        Check(!linked.HasSkill(client) && !outside.EnumerateFileSystemInfos().Any(), "no writes through linked ancestors");

        string externalFile = Path.Combine(outside.FullName, "other.md");
        File.Move(skill, externalFile);
        File.CreateSymbolicLink(skill, externalFile);
        File.WriteAllText(config, registration);
        await Reject(() => service.SetConnectedAsync(client, true));
        await service.SetConnectedAsync(client, false);
        Check(!service.IsConnected(client) && !service.HasSkill(client) && new FileInfo(skill).LinkTarget != null &&
            File.ReadAllBytes(externalFile).SequenceEqual(original), "MCP removal leaves a linked skill and its target intact");
    }
}
