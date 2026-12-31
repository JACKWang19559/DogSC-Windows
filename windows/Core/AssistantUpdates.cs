using System.Text.Json;

namespace DogSC.Core;

public static class AssistantUpdates
{
    // No CLI execution, cookies, authentication, redirects or tracing headers. The
    // requests are fixed for each provider and never include local version information.
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 256 * 1024
    };

    public static async Task<string?> LatestAsync(AssistantProvider provider, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? endpoint = provider switch
        {
            // The official Windows bootstrap scripts publish these release locations.
            AssistantProvider.Codex => "https://releases.openai.com/codex/channels/latest",
            AssistantProvider.Claude => "https://downloads.claude.ai/claude-code-releases/stable",
            // Gemini CLI promotes its stable releases to the public npm latest tag.
            AssistantProvider.Gemini => "https://registry.npmjs.org/@google/gemini-cli/latest",
            // https://antigravity.google/cli/install.ps1, Windows x64 manifest.
            AssistantProvider.Antigravity =>
                "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/windows_amd64.json",
            _ => null
        };
        if (endpoint == null) return null;
        try
        {
            var body = await Client.GetStringAsync(endpoint, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return ParseVersion(provider, body);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (HttpRequestException) { return null; }
    }

    internal static string? ParseVersion(AssistantProvider provider, string body)
    {
        // Accept just a canonical major.minor.patch. Never display a diagnostics
        // page, prerelease tag, download URL or any other part of the response.
        static string? Stable(string? value) =>
            Version.TryParse(value, out var version) && version.Build >= 0 &&
            version.Revision < 0 && version.ToString() == value ? value : null;
        if (provider == AssistantProvider.Claude) return Stable(body.Trim());
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions
            {
                MaxDepth = 24, AllowDuplicateProperties = false
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Field(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
            return provider switch
            {
                AssistantProvider.Codex when Field("tag_name") is { } tag &&
                    tag.StartsWith("rust-v", StringComparison.Ordinal) => Stable(tag[6..]),
                AssistantProvider.Gemini when Field("name") == "@google/gemini-cli" => Stable(Field("version")),
                AssistantProvider.Antigravity when Field("name") == null => Stable(Field("version")),
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    public static string OfficialUrl(AssistantProvider provider) => provider switch
    {
        AssistantProvider.Codex => "https://developers.openai.com/codex/cli/",
        AssistantProvider.Claude => "https://code.claude.com/docs/en/setup#update-manually",
        AssistantProvider.Gemini => "https://geminicli.com/docs/releases/#stable",
        AssistantProvider.Antigravity => "https://antigravity.google/docs/cli/reference/#updating-the-cli",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    public static async Task UpdateNativeAsync(AssistantTool tool, CancellationToken token)
    {
        if (tool.Script != null || UpdateCommand(tool) is not ("codex update" or "claude update" or "agy update"))
            throw new InvalidOperationException("请通过原安装渠道更新。");
        var dir = Directory.CreateTempSubdirectory("DogSC-update-");
        try
        {
            var result = await AssistantCli.RunAsync(tool, ["update"], null, dir.FullName,
                TimeSpan.FromMinutes(4), token).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new IOException("本机工具未完成更新。");
        }
        finally
        {
            try { dir.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // Return fixed text only. Never interpolate an executable path or network data
    // into a command. Shims, desktop bundles and unknown installers use the docs.
    public static string? UpdateCommand(AssistantTool tool)
    {
        if (tool.Executable == null || tool.Login == AssistantLogin.Missing) return null;
        static bool At(string path, string directory, string relative) =>
            Path.IsPathFullyQualified(directory) && string.Equals(path,
                Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)), StringComparison.OrdinalIgnoreCase);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (tool.Script is { } script)
        {
            if (!string.Equals(Path.GetFileName(tool.Executable), "node.exe", StringComparison.OrdinalIgnoreCase))
                return null;
            var prefix = Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX");
            if (string.IsNullOrWhiteSpace(prefix))
                prefix = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            return tool.Provider switch
            {
                AssistantProvider.Codex when At(script, prefix, "node_modules/@openai/codex/bin/codex.js") =>
                    "npm install -g @openai/codex@latest",
                AssistantProvider.Claude when At(script, prefix, "node_modules/@anthropic-ai/claude-code/cli.js") =>
                    "npm install -g @anthropic-ai/claude-code@stable",
                AssistantProvider.Gemini when At(script, prefix, "node_modules/@google/gemini-cli/dist/index.js") =>
                    "npm install -g @google/gemini-cli@latest",
                _ => null
            };
        }
        return tool.Provider switch
        {
            AssistantProvider.Codex when At(tool.Executable, local, "Programs/OpenAI/Codex/bin/codex.exe") =>
                "codex update",
            AssistantProvider.Claude when At(tool.Executable,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/bin/claude.exe") =>
                "claude update",
            AssistantProvider.Antigravity when At(tool.Executable, local, "agy/bin/agy.exe") => "agy update",
            _ => null
        };
    }
}
