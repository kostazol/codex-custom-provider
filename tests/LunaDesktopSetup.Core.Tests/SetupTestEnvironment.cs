using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Processes;

namespace LunaDesktopSetup.Core.Tests;

internal sealed class SetupTestEnvironment : IDisposable
{
    private readonly HttpClient httpClient;
    private readonly byte[] payload;

    public SetupTestEnvironment() : this(false)
    {
    }

    public SetupTestEnvironment(bool windowsZipNames)
    {
        Root = Path.Combine(Path.GetTempPath(), "luna-desktop-core-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new DesktopSetupPaths(Path.Combine(Root, "codex-home"), Path.Combine(Root, "private-profile"), Path.Combine(Root, "application", "packages"), Path.Combine(Root, "application"), Path.Combine(Root, "isolated-user"));
        Directory.CreateDirectory(Paths.UserProfile);
        var installation = new DesktopInstallation("26.1106.6628.0", Path.Combine(Root, "desktop", "codex.exe"), Path.Combine(Root, "desktop", "ChatGPT.exe"));
        DesktopLocator = new TestDesktopLocator(installation);
        Directory.CreateDirectory(Path.Combine(Root, "desktop"));
        File.WriteAllBytes(installation.CliPath, []);
        File.WriteAllBytes(installation.ExecutablePath, []);
        ProcessChecker = new TestProcessChecker(false);
        ProcessRunner = new TestProcessRunner((call, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var auth = Path.Combine(Paths.CodexHome, "auth.json");
            if (call.Arguments.SequenceEqual(["logout"]) && File.Exists(auth))
            {
                File.Delete(auth);
            }

            return Task.FromResult(new ProcessResult(0, "{\"pluginId\":\"custom-provider-limits@custom-provider-local\",\"version\":\"0.3.0\",\"installed\":true,\"enabled\":true}", ""));
        });
        HttpHandler = new TestHttpHandler(HttpStatusCode.OK);
        httpClient = new HttpClient(HttpHandler);
        payload = CreatePayload(windowsZipNames);
        File.WriteAllText(ApplicationExecutable, "synthetic application executable");
    }

    public string Root { get; }

    public DesktopSetupPaths Paths { get; }

    public TestDesktopLocator DesktopLocator { get; }

    public TestProcessChecker ProcessChecker { get; }

    public TestProcessRunner ProcessRunner { get; }

    public TestHttpHandler HttpHandler { get; }

    public TestTrayStartupRegistration TrayStartup { get; } = new();

    public string ApplicationExecutable => Path.Combine(Root, "CodexCustomProvider.exe");

    public DesktopSetupService CreateService(bool captureDiagnostics = false, Version? applicationVersion = null)
    {
        return new DesktopSetupService(Paths, DesktopLocator, ProcessChecker, ProcessRunner, new CodexLbClient(httpClient), () => new MemoryStream(payload, false), TrayStartup, () => ApplicationExecutable, captureDiagnostics, applicationVersion);
    }

    public void WriteProvider(string baseUrl, string key)
    {
        Directory.CreateDirectory(Paths.CodexHome);
        var original = "model = \"custom-model\"\r\nmodel_reasoning_effort = \"high\"\r\nunrelated = true\r\n";
        var config = new CodexConfigEditor().Apply(original, new Uri(baseUrl.TrimEnd('/') + "/backend-api/codex"), null, null, true);
        File.WriteAllText(Path.Combine(Paths.CodexHome, "config.toml"), config, new UTF8Encoding(false));
        var environment = new CodexEnvEditor().Apply("# Keep this setting.\r\nOTHER_KEY=\"unchanged\"\r\n", key);
        File.WriteAllText(Path.Combine(Paths.CodexHome, ".env"), environment, new UTF8Encoding(false));
    }

    public void WritePrivateProfile(string baseUrl, string key)
    {
        Directory.CreateDirectory(Paths.PrivateProfileHome);
        var config = "# Managed by Luna Limits.\r\n[model_providers.codex-lb]\r\nbase_url = " + JsonSerializer.Serialize(baseUrl) + "\r\n";
        var environment = new CodexEnvEditor().Apply("# Managed by Luna Limits.\r\n", key);
        File.WriteAllText(Path.Combine(Paths.PrivateProfileHome, "config.toml"), config, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(Paths.PrivateProfileHome, ".env"), environment, new UTF8Encoding(false));
    }

    public string WriteMarketplaceRegistration(bool includeForeignEntry, bool pluginEnabled)
    {
        var marketplace = Path.Combine(Root, "previous-marketplace");
        var catalogDirectory = Path.Combine(marketplace, ".agents", "plugins");
        var pluginDirectory = Path.Combine(marketplace, "plugins", "custom-provider-limits");
        Directory.CreateDirectory(catalogDirectory);
        Directory.CreateDirectory(pluginDirectory);
        var plugins = new List<object>
        {
            new { name = "custom-provider-limits", source = new { source = "local", path = "./plugins/custom-provider-limits" } }
        };
        if (includeForeignEntry)
        {
            plugins.Add(new { name = "unrelated-plugin", source = new { source = "local", path = "./plugins/unrelated-plugin" } });
        }

        File.WriteAllText(Path.Combine(catalogDirectory, "marketplace.json"), JsonSerializer.Serialize(new { name = "custom-provider-local", plugins }), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(pluginDirectory, "plugin.json"), "{\"name\":\"custom-provider-limits\",\"version\":\"0.1.4\"}", new UTF8Encoding(false));
        var config = "\r\n[marketplaces.custom-provider-local]\r\nsource_type = \"local\"\r\nsource = " + JsonSerializer.Serialize(marketplace) + "\r\n\r\n[plugins.\"custom-provider-limits@custom-provider-local\"]\r\nenabled = " + (pluginEnabled ? "true" : "false") + "\r\n\r\n[plugins.\"unrelated@personal\"]\r\nenabled = false\r\n";
        File.AppendAllText(Path.Combine(Paths.CodexHome, "config.toml"), config, new UTF8Encoding(false));
        return marketplace;
    }

    public void Dispose()
    {
        httpClient.Dispose();
        var resolved = Path.GetFullPath(Root);
        var temporaryRoot = Path.GetFullPath(Path.GetTempPath());
        Assert.Equal(temporaryRoot.TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(resolved), StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith("luna-desktop-core-test-", Path.GetFileName(resolved));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var files = Directory.EnumerateFiles(resolved, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });
                foreach (var file in files)
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                    }
                }

                Directory.Delete(resolved, true);
                break;
            }
            catch (Exception error) when (attempt < 39 && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static byte[] CreatePayload(bool windowsZipNames)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            Add("marketplace/.agents/plugins/marketplace.json", "{\"name\":\"custom-provider-local\",\"plugins\":[{\"name\":\"custom-provider-limits\",\"source\":{\"source\":\"local\",\"path\":\"./plugins/custom-provider-limits\"},\"policy\":{\"installation\":\"AVAILABLE\",\"authentication\":\"ON_INSTALL\"},\"category\":\"Productivity\"}]}");
            Add("marketplace/plugins/custom-provider-limits/plugin.json", "{\"$schema\":\"https://agent-plugins.org/schemas/1.0.0/plugin.schema.json\",\"name\":\"custom-provider-limits\",\"version\":\"0.3.0\",\"description\":\"Test payload\"}");
            Add("marketplace/plugins/custom-provider-limits/mcp.json", "{\"$schema\":\"https://agent-plugins.org/schemas/1.0.0/mcp.schema.json\",\"mcpServers\":{\"custom-provider-limits\":{\"type\":\"stdio\",\"command\":\"OpencodeEtProxy.exe\",\"args\":[\"mcp-server\"],\"cwd\":\"${PLUGIN_ROOT}\"}}}");
            Add("marketplace/plugins/custom-provider-limits/connection.json", "{\"baseUrl\":\"https://provider.example\"}");
            Add("marketplace/plugins/custom-provider-limits/bin/OpencodeEtProxy.exe", "Synthetic worker fixture.");
            Add("marketplace/plugins/custom-provider-limits/ui/index.html", "<!doctype html><script src=\"app.js\"></script>");
            Add("marketplace/plugins/custom-provider-limits/ui/app.js", "// Static host UI fixture.");
            Add("marketplace/plugins/custom-provider-limits/assets/icon.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");

            void Add(string path, string content)
            {
                var entry = archive.CreateEntry(windowsZipNames ? path.Replace('/', '\\') : path);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }
}
