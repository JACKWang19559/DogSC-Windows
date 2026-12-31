using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DogSC.Core;

public enum AssistantClient { Claude, Codex, Antigravity, OpenCode }

/// <summary>User-scoped registrations point to the stable launcher, never to an editor session.</summary>
public sealed class AssistantConnections(string launcher, string? home = null)
{
    private enum Registration { Missing, Ours, Other }
    private static readonly SemaphoreSlim Changes = new(1);
    internal Func<AssistantClient, string[], CancellationToken, Task>? ClientCommand { get; init; }

    private string Configuration(AssistantClient client)
    {
        string root = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("找不到用户配置目录。");
        string Folder(string variable, string fallback)
        {
            var path = home == null ? Environment.GetEnvironmentVariable(variable) : null;
            if (string.IsNullOrWhiteSpace(path)) return Path.Combine(root, fallback);
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//"))
                throw new IOException("请为工具设置本机绝对配置目录。");
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var current = Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory);
            if (!current.Equals(root, StringComparison.OrdinalIgnoreCase) &&
                (full.Equals(current, StringComparison.OrdinalIgnoreCase) ||
                 full.StartsWith(current + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("请为工具设置工程之外的用户配置目录。");
            return full;
        }
        switch (client)
        {
            case AssistantClient.Claude:
                if (home == null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")))
                    throw new IOException("Claude Code 使用自定义配置目录，请复制 MCP 配置手动连接。");
                return Path.Combine(root, ".claude.json");
            case AssistantClient.Codex:
                return Path.Combine(Folder("CODEX_HOME", ".codex"), "config.toml");
            case AssistantClient.Antigravity:
                return Path.Combine(root, ".gemini", "config", "mcp_config.json");
            case AssistantClient.OpenCode:
                var path = Path.Combine(Folder("XDG_CONFIG_HOME", ".config"), "opencode", "opencode.json");
                RejectLinkedPath(path);
                RejectLinkedPath(path + "c");
                if (File.Exists(path) && File.Exists(path + "c"))
                    throw new IOException("检测到多份 OpenCode 配置，请手动选择要修改的配置。");
                return File.Exists(path + "c") ? path + "c" : path;
            default: throw new ArgumentOutOfRangeException(nameof(client));
        }
    }

    public bool IsConnected(AssistantClient client)
    {
        try { return Inspect(client, Read(Configuration(client)), out _) == Registration.Ours; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return false; }
    }

    public bool SupportsSkill(AssistantClient client) =>
        client is AssistantClient.Claude or AssistantClient.Codex or AssistantClient.Antigravity;

    private static AssistantClientSkill Skill(AssistantClient client, string configuration)
    {
        string folder = Path.GetDirectoryName(configuration)!;
        string root = client switch
        {
            AssistantClient.Claude => Path.Combine(folder, ".claude"),
            AssistantClient.Codex => folder,
            AssistantClient.Antigravity => Path.Combine(Path.GetDirectoryName(folder)!, "antigravity-cli"),
            _ => throw new ArgumentOutOfRangeException(nameof(client))
        };
        return new AssistantClientSkill(Path.GetFullPath(Path.Combine(root, "skills", "dogsc-editor", "SKILL.md")));
    }

    public bool HasSkill(AssistantClient client)
    {
        try { return SupportsSkill(client) && Skill(client, Configuration(client)).IsInstalled(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    // Revoking access takes precedence even if the user edited, moved or locked the skill.
    private static void RemoveUnchanged(AssistantClientSkill? skill)
    {
        try { skill?.Remove(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public async Task SetConnectedAsync(AssistantClient client, bool connect, CancellationToken token = default)
    {
        await Changes.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!Path.IsPathFullyQualified(launcher) || launcher.StartsWith(@"\\") || launcher.StartsWith("//") ||
                !Path.GetFileName(launcher).Equals("DogSC.Mcp.exe", StringComparison.OrdinalIgnoreCase) ||
                (connect && !File.Exists(launcher)))
                throw new IOException("找不到 DogSC 的 MCP 启动程序，请重新安装。");
            string path = Configuration(client);
            var original = Read(path);
            var state = Inspect(client, original, out var patch, buildPatch: true);
            if (state == Registration.Other)
                throw new IOException("已有名为 dogsc 的其他配置，已保留原设置。请先检查同名连接。");
            token.ThrowIfCancellationRequested();
            var skill = SupportsSkill(client) ? Skill(client, path) : null;
            bool installed = connect && skill?.Install() == true;
            try
            {
                token.ThrowIfCancellationRequested();
                if (connect != (state == Registration.Ours))
                    await ChangeRegistrationAsync(client, connect, path, original, patch, token).ConfigureAwait(false);
            }
            catch
            {
                if (installed) RemoveUnchanged(skill);
                throw;
            }
            if (!connect) RemoveUnchanged(skill);
        }
        catch (JsonException) { throw new IOException("无法安全读取工具配置，请检查 JSON 格式和重复的字段。"); }
        finally { Changes.Release(); }
    }

    private async Task ChangeRegistrationAsync(AssistantClient client, bool connect, string path, byte[]? original,
        byte[]? patch, CancellationToken token)
    {
        if (client is AssistantClient.Claude or AssistantClient.Codex)
        {
            string[] scope = client == AssistantClient.Claude ? ["--scope", "user"] : [];
            string[] command = connect
                ? ["mcp", "add", .. scope, "dogsc", "--", launcher, "--active"]
                : ["mcp", "remove", .. scope, "dogsc"];
            if (ClientCommand != null) await ClientCommand(client, command, token).ConfigureAwait(false);
            else
            {
                // An alternate home is an isolated fixture; never pass it to a real user's CLI.
                if (home != null) throw new IOException("未指定隔离的 MCP 客户端。");
                await RegisterAsync(client, command, path, original, token).ConfigureAwait(false);
            }
        }
        else Replace(path, original, patch!, token);
        if (Inspect(client, Read(path), out _) != (connect ? Registration.Ours : Registration.Missing))
            throw new IOException("工具没有确认这次更改，请检查 MCP 设置。");
    }

    private static async Task RegisterAsync(AssistantClient client, string[] command, string path, byte[]? original,
        CancellationToken token)
    {
        var provider = client == AssistantClient.Claude ? AssistantProvider.Claude : AssistantProvider.Codex;
        var tools = await AssistantCli.DetectLocalAsync(AssistantCli.DiscoveryDirectories(),
            Environment.CurrentDirectory, AssistantCli.RunAsync, token, versionOnly: provider).ConfigureAwait(false);
        var tool = tools.Single(t => t.Provider == provider);
        if (tool.Executable == null) throw new IOException($"请先安装 {tool.Name}，或复制 MCP 配置手动连接。");
        var work = Directory.CreateTempSubdirectory("DogSC-mcp-");
        try
        {
            CheckUnchanged(path, original);
            var result = await AssistantCli.RunAsync(tool, command, null, work.FullName,
                TimeSpan.FromSeconds(25), token).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new IOException($"{tool.Name} 未完成配置，请检查工具版本和 MCP 设置。");
        }
        finally
        {
            try { work.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void RejectLinkedPath(string path)
    {
        var parts = new Stack<string>();
        for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
            parts.Push(part);
        foreach (string part in parts)
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("配置路径包含链接，已保留原文件。");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
        }
    }

    private static byte[]? Read(string path)
    {
        RejectLinkedPath(path);
        var file = new FileInfo(path);
        if (Directory.Exists(path) || (file.Exists && file.LinkTarget != null))
            throw new IOException("无法安全编辑此配置路径。");
        if (!file.Exists) return null;
        if (file.Length > 16 * 1024 * 1024) throw new IOException("配置文件过大，请手动连接。");
        return File.ReadAllBytes(path);
    }

    private static void CheckUnchanged(string path, byte[]? original)
    {
        var current = Read(path);
        if ((current == null) != (original == null) || !current.AsSpan().SequenceEqual(original))
            throw new IOException("其他程序刚修改了配置，请刷新后重试。");
    }

    private static void Replace(string path, byte[]? original, byte[] updated, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = Path.Combine(folder.FullName, $".dogsc-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(updated);
            CheckUnchanged(path, original);
            token.ThrowIfCancellationRequested();
            if (original == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
    }

    // Only the official CLI edits TOML. Recognize its simple stdio table, refusing ambiguous,
    // disabled or extended matches instead of replacing an unrelated server.
    private Registration InspectCodex(byte[]? data)
    {
        if (data == null) return Registration.Missing;
        bool inside = false, found = false, command = false, args = false;
        using var lines = new StringReader(new UTF8Encoding(false, true).GetString(data).TrimStart('\ufeff'));
        while (lines.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            bool header = line.StartsWith('[');
            var key = Regex.Replace(line.Split(header ? '#' : '=', 2)[0], """[\s'"]""", "");
            if (Regex.IsMatch(key, @"\\[uU][0-9A-Fa-f]{4}")) return Registration.Other;
            if (header)
            {
                inside = key == "[mcp_servers.dogsc]";
                if (inside)
                {
                    if (found) return Registration.Other;
                    found = true;
                }
                else if (Regex.IsMatch(key, @"(?i)^\[+mcp_servers\.dogsc(?:[.\]]|$)"))
                    return Registration.Other;
                continue;
            }
            if (key.Equals("mcp_servers", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("mcp_servers.dogsc", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("mcp_servers.dogsc.", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("dogsc", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("dogsc.", StringComparison.OrdinalIgnoreCase)) return Registration.Other;
            if (!inside) continue;
            int eq = line.IndexOf('=');
            if (eq < 0) return Registration.Other;
            string value = line[(eq + 1)..].Trim();
            if (key == "command" && !command)
            {
                string? path = value.StartsWith('\'') && value.EndsWith('\'') && value.Length >= 2
                    ? value[1..^1] : JsonSerializer.Deserialize<string>(value);
                command = SameLauncher(path);
                if (!command) return Registration.Other;
            }
            else if (key == "args" && !args && Regex.IsMatch(value, """^\[\s*(?:"--active"|'--active')\s*,?\s*\]$"""))
                args = true;
            else if (key != "enabled" || value != "true") return Registration.Other;
        }
        return !found ? Registration.Missing : command && args ? Registration.Ours : Registration.Other;
    }

    private bool SameLauncher(string? path) => string.Equals(path?.Replace('/', '\\'),
        launcher.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    private bool MatchesJson(JsonElement server, bool openCode)
    {
        if (server.ValueKind != JsonValueKind.Object) return false;
        var keys = new HashSet<string>();
        foreach (var property in server.EnumerateObject())
        {
            if (!keys.Add(property.Name)) return false;
            var value = property.Value;
            bool Text(string expected) => value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);
            bool valid = property.Name switch
            {
                "command" when openCode => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2 &&
                    value[0].ValueKind == JsonValueKind.String && SameLauncher(value[0].GetString()) &&
                    value[1].ValueKind == JsonValueKind.String && value[1].ValueEquals("--active"),
                "command" => value.ValueKind == JsonValueKind.String && SameLauncher(value.GetString()),
                "args" when !openCode => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1 &&
                    value[0].ValueKind == JsonValueKind.String && value[0].ValueEquals("--active"),
                "type" => Text(openCode ? "local" : "stdio"),
                "env" when !openCode => value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any(),
                "enabled" => value.ValueKind == JsonValueKind.True,
                _ => false
            };
            if (!valid) return false;
        }
        return keys.Contains("command") && keys.Contains(openCode ? "type" : "args");
    }

    // Track UTF-8 offsets, so insertion/removal leaves unrelated JSON(C), comments and BOM untouched.
    private sealed record Field(int Key, int Value, int End);
    private static Field? FieldAt(byte[] data, int offset, string key, out int open, out int close,
        out int preceding, out int following)
    {
        var reader = new Utf8JsonReader(data.AsSpan(offset), new JsonReaderOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        open = offset + (int)reader.BytesConsumed;
        preceding = following = -1;
        Field? match = null;
        int last = -1;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            int start = offset + (int)reader.TokenStartIndex;
            if (match != null && following < 0) following = start;
            bool matches = reader.ValueTextEquals(key);
            if (!matches && string.Equals(reader.GetString(), key, StringComparison.OrdinalIgnoreCase))
                throw new JsonException();
            if (!reader.Read()) throw new JsonException();
            int value = offset + (int)reader.TokenStartIndex;
            reader.Skip();
            if (matches)
            {
                if (match != null) throw new JsonException();
                preceding = last;
                match = new Field(start, value, offset + (int)reader.BytesConsumed);
            }
            last = offset + (int)reader.BytesConsumed;
        }
        if (reader.TokenType != JsonTokenType.EndObject) throw new JsonException();
        close = offset + (int)reader.TokenStartIndex;
        if (match == null) preceding = last;
        if (offset <= 3 && reader.Read()) throw new JsonException();
        return match;
    }

    private Registration Inspect(AssistantClient client, byte[]? source, out byte[]? patch, bool buildPatch = false)
    {
        patch = null;
        if (client == AssistantClient.Codex) return InspectCodex(source);
        bool openCode = client == AssistantClient.OpenCode;
        string key = openCode ? "mcp" : "mcpServers";
        byte[] data = source ?? "{}"u8.ToArray();
        int bom = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        var servers = FieldAt(data, bom, key, out int open, out _, out int previous, out _);
        if (servers != null)
        {
            var item = FieldAt(data, servers.Value, "dogsc", out open, out int close, out previous, out int next);
            if (item != null)
            {
                using var json = JsonDocument.Parse(data.AsMemory(item.Value, item.End - item.Value),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (!MatchesJson(json.RootElement, openCode)) return Registration.Other;
                if (buildPatch && client != AssistantClient.Claude)
                {
                    int comma = Comma(data, item.End, next < 0 ? close : next);
                    if (comma >= 0) patch = [.. data.AsSpan(0, item.Key), .. data.AsSpan(item.End, comma - item.End),
                        .. data.AsSpan(comma + 1)];
                    else if (previous >= 0)
                    {
                        comma = Comma(data, previous, item.Key);
                        if (comma < 0) throw new JsonException();
                        patch = [.. data.AsSpan(0, comma), .. data.AsSpan(comma + 1, item.Key - comma - 1),
                            .. data.AsSpan(item.End)];
                    }
                    else patch = [.. data.AsSpan(0, item.Key), .. data.AsSpan(item.End)];
                }
                return Registration.Ours;
            }
        }
        if (!buildPatch || client == AssistantClient.Claude) return Registration.Missing;
        string entry = "\"dogsc\":" + (openCode
            ? JsonSerializer.Serialize(new { type = "local", command = new[] { launcher, "--active" }, enabled = true })
            : JsonSerializer.Serialize(new { command = launcher, args = new[] { "--active" } }));
        if (servers == null) entry = "\"" + key + "\":{" + entry + "}";
        if (previous >= 0) entry += ",";
        patch = [.. data.AsSpan(0, open), .. Encoding.UTF8.GetBytes(entry), .. data.AsSpan(open)];
        return Registration.Missing;
    }

    private static int Comma(byte[] data, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (data[i] == ',') return i;
            if (data[i] != '/' || i + 1 >= end) continue;
            if (data[i + 1] == '/')
                while (i < end && data[i] != '\n' && data[i] != '\r') i++;
            else if (data[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < end && !(data[i] == '*' && data[i + 1] == '/')) i++;
                i++;
            }
        }
        return -1;
    }
}
