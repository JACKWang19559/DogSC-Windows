using System.Text.Json;
using System.Text.RegularExpressions;

namespace DogSC.Core;

public static partial class AssistantCli
{
    public static Task<IReadOnlyList<AssistantTool>> DetectAsync(CancellationToken token = default) =>
        Task.Run(() => DetectLocalAsync(DiscoveryDirectories(), Environment.CurrentDirectory, RunAsync, token), token);

    internal static IEnumerable<string> DiscoveryDirectories()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Path.Combine(local, "Programs", "OpenAI", "Codex", "bin");
        yield return Path.Combine(home, ".local", "bin");
        yield return Path.Combine(programs, "nodejs");
        yield return Path.Combine(local, "Programs", "nodejs");
        yield return Path.Combine(local, "Microsoft", "WinGet", "Links");
        yield return Path.Combine(home, ".antigravity", "bin");
        yield return Path.Combine(local, "agy", "bin");
        yield return Path.Combine(local, "Programs", "Antigravity", "bin");
        yield return Path.Combine(roaming, "npm");
        yield return Path.Combine(home, ".npm-global");
        yield return Path.Combine(home, ".volta", "bin");
        yield return Path.Combine(home, ".bun", "bin");
        yield return Path.Combine(home, "scoop", "shims");
        yield return Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX") ?? "";
        foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            yield return path;
    }

    // Never let the shell resolve a bare command, a local project shim or a relative PATH entry.
    private static string? LocalDirectory(string value, string current)
    {
        var path = value.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//")) return null;
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(path)!;
            if (path == root || path.Equals(current, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(current + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                path.Split(Path.DirectorySeparatorChar).Contains("node_modules", StringComparer.OrdinalIgnoreCase))
                return null;
            if (OperatingSystem.IsWindows() && (root.Length != 3 || !char.IsAsciiLetter(root[0]) ||
                new DriveInfo(root).DriveType != DriveType.Fixed)) return null;
            return path;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    internal delegate Task<(int ExitCode, string Output, string Error)> DiscoveryRunner(
        AssistantTool tool, IEnumerable<string> args, string? input, string workDir, TimeSpan timeout, CancellationToken token);

    internal static async Task<IReadOnlyList<AssistantTool>> DetectLocalAsync(IEnumerable<string> paths,
        string currentDirectory, DiscoveryRunner run, CancellationToken token = default, AssistantProvider? versionOnly = null)
    {
        token.ThrowIfCancellationRequested();
        string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentDirectory));
        var directories = paths.Select(p => LocalDirectory(p, current)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? node = directories.Select(d => Path.Combine(d, "node.exe")).FirstOrDefault(File.Exists);
        return await Task.WhenAll(
            Detect(AssistantProvider.Codex, "codex", "@openai/codex/bin/codex.js"),
            Detect(AssistantProvider.Claude, "claude", "@anthropic-ai/claude-code/cli.js"),
            Detect(AssistantProvider.Gemini, "gemini", "@google/gemini-cli/dist/index.js"),
            Detect(AssistantProvider.Antigravity, "agy", null)).ConfigureAwait(false);

        IEnumerable<AssistantTool> Candidates(AssistantProvider provider, string command, string? entry)
        {
            foreach (string dir in directories)
            {
                string exe = Path.Combine(dir, command + ".exe");
                if (File.Exists(exe)) yield return new(provider, exe, null, null, AssistantLogin.Unknown);
            }
            if (node == null || entry == null) yield break;
            // Windows npm installs modules directly under <prefix>\node_modules, next to its .cmd shims.
            foreach (string dir in directories)
            {
                string script = Path.GetFullPath(Path.Combine(dir, "node_modules", entry));
                if (!File.Exists(script) || script.StartsWith(current + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)) continue;
                string adjacent = Path.Combine(dir, "node.exe");
                yield return new(provider, File.Exists(adjacent) ? adjacent : node, script, null, AssistantLogin.Unknown);
            }
        }

        async Task<AssistantTool> Detect(AssistantProvider provider, string command, string? entry)
        {
            if (versionOnly != null && versionOnly != provider)
                return new(provider, null, null, null, AssistantLogin.Missing);
            foreach (var candidate in Candidates(provider, command, entry))
            {
                var result = await Query(candidate, "--version").ConfigureAwait(false);
                if (result.ExitCode != 0) continue;
                var version = ParseToolVersion(provider, result.Output + "\n" + result.Error);
                if (version == null) continue;
                var tool = candidate with { Version = version };
                if (versionOnly != null) return tool;
                switch (provider)
                {
                    case AssistantProvider.Codex:
                        result = await Query(tool, "login", "status").ConfigureAwait(false);
                        var login = CodexLogin(result.ExitCode, result.Output + "\n" + result.Error);
                        if (login is not (AssistantLogin.SignedIn or AssistantLogin.ApiKey))
                            return tool with { Login = login };
                        result = await Query(tool, "debug", "models", "--bundled").ConfigureAwait(false);
                        tool = tool with { Login = login };
                        return result.ExitCode == 0 ? WithBundledModels(tool, result.Output) : tool;
                    case AssistantProvider.Claude:
                        result = await Query(tool, "auth", "status", "--json").ConfigureAwait(false);
                        return tool with { Login = ClaudeLogin(result.ExitCode, result.Output) };
                    case AssistantProvider.Antigravity:
                        // Older CLIs may interpret an unknown subcommand as a prompt.
                        result = await Query(tool, "--help").ConfigureAwait(false);
                        if (result.ExitCode != 0 || !Regex.IsMatch(result.Output + "\n" + result.Error,
                            @"(?im)^[ \t]*models[ \t]+(?:list|show|display)\b")) return tool;
                        result = await Query(tool, "models").ConfigureAwait(false);
                        if (result.ExitCode != 0) return tool;
                        var models = AntigravityModels(result.Output + "\n" + result.Error);
                        return models.Length == 0 ? tool : tool with { Login = AssistantLogin.SignedIn, Models = models };
                    default:
                        // Gemini has no reliable non-interactive login check.
                        return tool;
                }
            }
            return new(provider, null, null, null, AssistantLogin.Missing);
        }

        async Task<(int ExitCode, string Output, string Error)> Query(AssistantTool tool, params string[] args)
        {
            token.ThrowIfCancellationRequested();
            var work = Directory.CreateTempSubdirectory("DogSC-detect-");
            try
            {
                return await run(tool, args, null, work.FullName, TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException or UnauthorizedAccessException)
            {
                token.ThrowIfCancellationRequested();
                return (-1, "", "");
            }
            finally
            {
                try { work.Delete(true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string? ParseToolVersion(AssistantProvider provider, string output)
    {
        string label = provider switch
        {
            AssistantProvider.Codex => @"codex(?:-cli)?",
            AssistantProvider.Claude => @"claude(?: code)?",
            AssistantProvider.Gemini => @"gemini(?: cli)?",
            _ => @"(?:agy|antigravity(?: cli)?)"
        };
        var match = Regex.Match(output,
            $@"(?im)^[ \t]*(?:{label}[ \t]+(?:version[ \t]+)?)?v?(\d{{1,6}}\.\d{{1,6}}\.\d{{1,6}})\b");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static AssistantLogin CodexLogin(int code, string output)
    {
        if (output.Contains("not logged in", StringComparison.OrdinalIgnoreCase)) return AssistantLogin.SignedOut;
        if (code != 0 || !output.Contains("logged in", StringComparison.OrdinalIgnoreCase)) return AssistantLogin.Unknown;
        return Regex.IsMatch(output, @"(?i)\bapi[ _-]?key\b") ? AssistantLogin.ApiKey : AssistantLogin.SignedIn;
    }

    private static AssistantLogin ClaudeLogin(int code, string output)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("loggedIn", out var loggedIn))
                return AssistantLogin.Unknown;
            if (loggedIn.ValueKind == JsonValueKind.False) return AssistantLogin.SignedOut;
            if (code != 0 || loggedIn.ValueKind != JsonValueKind.True) return AssistantLogin.Unknown;
            if (root.TryGetProperty("authMethod", out var method) && method.ValueKind == JsonValueKind.String &&
                Regex.IsMatch(method.GetString()!, @"(?i)^api[ _-]?key$")) return AssistantLogin.ApiKey;
            if (root.TryGetProperty("apiKeySource", out var source) && source.ValueKind == JsonValueKind.String &&
                source.GetString() is { Length: > 0 } value && !value.Equals("none", StringComparison.OrdinalIgnoreCase))
                return AssistantLogin.ApiKey;
            return AssistantLogin.SignedIn;
        }
        catch (JsonException) { return AssistantLogin.Unknown; }
    }

    private static AssistantTool WithBundledModels(AssistantTool tool, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
                return tool;
            var catalog = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object ||
                    !model.TryGetProperty("visibility", out var visibility) || visibility.ValueKind != JsonValueKind.String ||
                    !visibility.ValueEquals("list") || !model.TryGetProperty("slug", out var id) ||
                    id.ValueKind != JsonValueKind.String) continue;
                var slug = id.GetString()!;
                if (!Regex.IsMatch(slug, @"\A[A-Za-z0-9][A-Za-z0-9._/-]{0,99}\z") || catalog.ContainsKey(slug)) continue;
                var reported = new HashSet<string>(StringComparer.Ordinal);
                if (model.TryGetProperty("supported_reasoning_levels", out var levels) && levels.ValueKind == JsonValueKind.Array)
                    foreach (var level in levels.EnumerateArray())
                        if (level.ValueKind == JsonValueKind.Object && level.TryGetProperty("effort", out var effort) &&
                            effort.ValueKind == JsonValueKind.String)
                            reported.Add(effort.GetString()!);
                catalog.Add(slug, AssistantTool.CodexEfforts.Where(reported.Contains).ToArray());
            }
            return catalog.Count == 0 ? tool : tool with { Models = catalog.Keys.ToArray(), ModelEfforts = catalog };
        }
        catch (JsonException) { return tool; }
    }

    private static string[] AntigravityModels(string text) =>
        Regex.Matches(text, @"(?m)^[ \t]*([a-zA-Z0-9][a-zA-Z0-9._/-]{0,99})(?:\t| {2,})[ \t]*\S")
            .Select(match => match.Groups[1].Value)
            .Where(slug => slug.ToLowerInvariant() is not ("slug" or "id" or "model" or "name" or "alias"))
            .Distinct().ToArray();
}
