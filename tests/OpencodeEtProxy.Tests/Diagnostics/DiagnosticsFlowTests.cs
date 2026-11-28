using System.Net;
using OpencodeEtProxy.Application;
using OpencodeEtProxy.Cli;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Diagnostics;
using OpencodeEtProxy.Tests.Codex;
using OpencodeEtProxy.Tests.CodexLb;

namespace OpencodeEtProxy.Tests.Diagnostics;

[Collection("Codex environment")]
public sealed class DiagnosticsFlowTests : IDisposable
{
    private const string Key = "sk-clb-key";
    private const string Sentinel = "UNRELATED_CONFIG_SENTINEL";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"OpencodeEtProxy-flow-tests-{Guid.NewGuid():N}");
    private readonly string? originalKey = Environment.GetEnvironmentVariable("CODEXLB_API_KEY");
    private readonly StringWriter console = new();
    private readonly InvocationDiagnostics diagnostics;
    private string Home => Path.Combine(root, "home");
    private string CodexHome => Path.Combine(Home, "codex");

    public DiagnosticsFlowTests()
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", null);
        diagnostics = new InvocationDiagnostics(console, Path.Combine(root, "reports"));
        Directory.CreateDirectory(CodexHome);
        File.WriteAllText(Path.Combine(CodexHome, ".env"), $"OTHER={Sentinel}\n");
        File.WriteAllText(Path.Combine(CodexHome, "config.toml"), $"other = '{Sentinel}'\n");
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task HttpFailure_ReportsStatusWithoutBodyHeadersOrKeys(int status)
    {
        var application = CreateApplication(_ => new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(Sentinel + Key), ReasonPhrase = Sentinel });

        Assert.Equal(ExitCodes.EndpointFailure, await application.RunAsync(Options(), CancellationToken.None));

        AssertReport("ModelsEndpoint", $"HTTP {status}");
        Assert.False(Directory.Exists(Path.Combine(CodexHome, ".OpencodeEtProxy-codex")));
    }

    [Theory]
    [InlineData("not json UNRELATED_CONFIG_SENTINEL sk-clb-key")]
    [InlineData("[]")]
    [InlineData("{\"data\":{\"secret\":\"UNRELATED_CONFIG_SENTINEL\"}}")]
    [InlineData("{\"data\":[{\"id\":42}]}")]
    [InlineData("{\"data\":[\"UNRELATED_CONFIG_SENTINEL\"]}")]
    public async Task MalformedModels_ReportsSafeShapeAndInnerCauses(string body)
    {
        var application = CreateApplication(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

        Assert.Equal(ExitCodes.EndpointFailure, await application.RunAsync(Options(), CancellationToken.None));

        var report = AssertReport("ModelsEndpoint", "Code: ModelsShape");
        Assert.Contains("InvalidDataException", report);
        if (body.StartsWith("not json", StringComparison.Ordinal))
        {
            Assert.Contains("Line: 1", report);
        }
    }

    [Fact]
    public async Task TomlSyntax_ReportsPreflightPathAndPosition_BeforeHttpOrWrites()
    {
        var path = Path.Combine(CodexHome, "config.toml");
        File.WriteAllText(path, $"other = '{Sentinel}'\nbroken = [\n");
        var before = File.ReadAllBytes(path);
        var application = CreateApplication(_ => throw new Xunit.Sdk.XunitException("HTTP must not run"));

        Assert.Equal(ExitCodes.ConfigurationFailure, await application.RunAsync(Options(), CancellationToken.None));

        var report = AssertReport("CodexPreflight", "Code: TomlSyntax");
        Assert.Contains(path, report);
        Assert.Contains("Line:", report);
        Assert.Contains("column:", report);
        Assert.Contains("1-based", report);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Path.Combine(CodexHome, ".OpencodeEtProxy-codex")));
    }

    [Fact]
    public async Task MissingModel_ReportsActionWithoutEchoingModelInput()
    {
        var application = CreateApplication();

        Assert.Equal(ExitCodes.EndpointFailure, await application.RunAsync(Options() with { Model = "gpt-5.6-" + Sentinel }, CancellationToken.None));

        var report = AssertReport("ModelSelection", "Code: MissingModel");
        Assert.Contains("--model", report);
    }

    [Fact]
    public async Task UnexpectedHttpFailure_ReportsStageAndType_NotArbitraryMessage()
    {
        var application = CreateApplication(_ => throw new ApplicationException(Key + Sentinel));

        Assert.Equal(ExitCodes.ConfigurationFailure, await application.RunAsync(Options(), CancellationToken.None));

        var report = AssertReport("ModelsEndpoint", "Code: Unknown");
        Assert.Contains("ApplicationException", report);
    }

    [Fact]
    public void CodexWritePermissionFailure_PreservesInnerCause_ReportsOnlyOnceAcrossWrapper()
    {
        diagnostics.Begin(Options());
        var original = new UnauthorizedAccessException(Key + Sentinel);
        var configurator = new CodexConfigurator(_ => throw original, diagnostics, new CodexProcessChecker(() => []));

        var wrapper = Assert.Throws<InvalidOperationException>(() => configurator.Configure(CodexHome, new Uri("https://example.test/backend-api/codex"), Key));
        diagnostics.Report(wrapper);

        Assert.Same(original, wrapper.InnerException);
        var report = AssertReport("CodexConfigure", "Code: PermissionDenied");
        Assert.Equal(1, report.Split("Stage: ").Length - 1);
        Assert.Equal($"other = '{Sentinel}'\n", File.ReadAllText(Path.Combine(CodexHome, "config.toml")));
    }

    [Fact]
    public void TomlSyntax_ReportsExactOneBasedPositionWithoutSourceExcerpt()
    {
        diagnostics.Begin(Options());
        diagnostics.SetStage(DiagnosticStage.CodexPreflight, Path.Combine(CodexHome, "config.toml"));
        var error = Assert.Throws<FormatException>(() => new CodexConfigEditor().Apply($"other = '{Sentinel}'\nbad = @\n", new Uri("https://example.test/backend-api/codex")));

        diagnostics.Report(error);

        Assert.Contains("Line: 2; column: 7 (1-based).", AssertReport("CodexPreflight", "Code: TomlSyntax"));
    }

    [Fact]
    public async Task RegisteredKey_IsRedactedFromPreflightContextBeforeHttp()
    {
        var home = Path.Combine(root, Key);
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "config.toml"), "broken = [");
        var application = CreateApplication(_ => throw new Xunit.Sdk.XunitException("HTTP must not run"));

        Assert.Equal(ExitCodes.ConfigurationFailure, await application.RunAsync(Options() with { CodexHome = home }, CancellationToken.None));

        Assert.Contains("[REDACTED]", AssertReport("CodexPreflight", "Code: TomlSyntax"));
    }

    private CommandOptions Options()
    {
        return new CommandOptions(InstallerCommand.Install, new Uri("https://example.test/v1/"), null, null, CodexHome, false);
    }

    private InstallerApplication CreateApplication(Func<HttpRequestMessage, HttpResponseMessage>? response = null)
    {
        var handler = new FakeHttpMessageHandler(request =>
        {
            Assert.Equal(Key, request.Headers.Authorization?.Parameter);
            return response?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[{\"id\":\"gpt-5.6-luna\"}]}") };
        });
        return new InstallerApplication(new CodexLbClient(new HttpClient(handler)), () => Key, diagnostics, new CodexProcessChecker(() => []), new NoopCodexPluginInstaller());
    }

    private string AssertReport(string stage, string detail)
    {
        var path = Assert.IsType<string>(diagnostics.ReportPath);
        var report = File.ReadAllText(path);
        Assert.Contains($"Stage: {stage}", report);
        Assert.Contains(detail, report);
        Assert.Contains(detail, console.ToString());
        Assert.Contains(path, console.ToString());
        Assert.DoesNotContain(Key, report + console);
        Assert.DoesNotContain(Sentinel, report + console);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "reports"), "diagnostic.txt", SearchOption.AllDirectories));
        return report;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", originalKey);
        Directory.Delete(root, true);
    }
}
