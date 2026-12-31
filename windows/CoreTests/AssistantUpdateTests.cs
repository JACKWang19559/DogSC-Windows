using DogSC.Core;

internal static class AssistantUpdateTests
{
    public static void Run()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("Assistant update: " + name);
        }
        static string? Parse(AssistantProvider p, string text) => AssistantUpdates.ParseVersion(p, text);
        const string gemini = """{"name":"@google/gemini-cli","version":"0.74.1"}""";
        const string agy = """{"version":"1.6.6","url":"https://invalid.example/ignore","sha512":"unused"}""";
        const string codex = """{"tag_name":"rust-v0.180.0","assets":[{"name":"9.9.9"}]}""";
        Check(Parse(AssistantProvider.Codex, codex) == "0.180.0", "Codex release tag");
        Check(Parse(AssistantProvider.Claude, "2.1.352\r\n") == "2.1.352", "Claude stable channel");
        Check(Parse(AssistantProvider.Gemini, gemini) == "0.74.1", "Gemini npm package");
        Check(Parse(AssistantProvider.Antigravity, agy) == "1.6.6", "Antigravity Windows manifest");
        Check(Parse(AssistantProvider.Gemini, agy) == null && Parse(AssistantProvider.Antigravity, gemini) == null,
            "Google products remain separate");
        Check(Parse(AssistantProvider.Gemini, gemini.Replace("gemini-cli", "gemini-cli-core")) == null,
            "reject other packages");
        Check(Parse(AssistantProvider.Codex, codex.Replace("rust-v", "")) == null, "unexpected tag");
        Check(Parse(AssistantProvider.Antigravity, """{"version":"2.0.0","version":"3.0.0"}""") == null,
            "ambiguous version");
        foreach (string bad in new[] { "", "1", "1.2", "1.2.3.4", "01.2.3", "1.02.03", "v1.2.3",
            "2147483648.0.1", "1.0.0-beta.1", "1.2.3+build", "1.2.3 && echo", "-1.2.3" })
        {
            Check(Parse(AssistantProvider.Claude, bad) == null &&
                Parse(AssistantProvider.Gemini, gemini.Replace("0.74.1", bad)) == null &&
                Parse(AssistantProvider.Codex, codex.Replace("0.180.0", bad)) == null &&
                Parse(AssistantProvider.Antigravity, agy.Replace("1.6.6", bad)) == null, "bad version " + bad);
        }
        foreach (var provider in Enum.GetValues<AssistantProvider>())
        {
            foreach (string malformed in new[] { "{}", "[]", "null", """{"version":1}""", "{", "<html>403</html>" })
                Check(Parse(provider, malformed) == null, "invalid metadata");
            var url = new Uri(AssistantUpdates.OfficialUrl(provider));
            Check(url.Scheme == Uri.UriSchemeHttps && url.Query == "", "official HTTPS URL");
            var unknown = new AssistantTool(provider, "unknown.exe", null, "1.2.3", AssistantLogin.Unknown);
            Check(AssistantUpdates.UpdateCommand(unknown) == null, "unknown channel");
            Check(AssistantUpdates.UpdateCommand(unknown with { Script = "index.js" }) == null, "unverified script");
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Path.IsPathFullyQualified(local))
        {
            var native = new AssistantTool(AssistantProvider.Antigravity, Path.Combine(local, "agy", "bin", "agy.exe"),
                null, "1.6.4", AssistantLogin.Unknown);
            Check(AssistantUpdates.UpdateCommand(native) == "agy update", "official agy install");
            Check(AssistantUpdates.UpdateCommand(native with { Provider = AssistantProvider.Gemini }) == null,
                "no Gemini update with agy");
        }
        // A pre-cancelled request must never contact any release service.
        try
        {
            AssistantUpdates.LatestAsync(AssistantProvider.Codex, new CancellationToken(true)).GetAwaiter().GetResult();
            throw new Exception("Assistant update: did not propagate cancellation");
        }
        catch (OperationCanceledException) { }
    }
}
