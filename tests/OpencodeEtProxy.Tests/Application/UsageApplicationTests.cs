using System.Net;
using System.Text.Json;
using OpencodeEtProxy.Application;
using OpencodeEtProxy.Cli;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Diagnostics;
using OpencodeEtProxy.Tests.Codex;
using OpencodeEtProxy.Tests.CodexLb;

namespace OpencodeEtProxy.Tests.Application;

[Collection("Codex environment")]
public sealed class UsageApplicationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "usage-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string? originalKey = Environment.GetEnvironmentVariable("CODEXLB_API_KEY");
    private readonly TextWriter originalOutput = Console.Out;
    private readonly StringWriter output = new();
    private readonly StringWriter errors = new();
    private readonly NoopCodexPluginInstaller codexPluginInstaller = new();
    private int checks;
    private int prompts;
    private int requests;

    public UsageApplicationTests()
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", null);
        Console.SetOut(output);
        Directory.CreateDirectory(Home);
    }

    private string Home => Path.Combine(root, "home");
    private string CodexHome => Path.Combine(Home, "codex");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Usage_EnvironmentKey_BypassesMalformedDesktopConfiguration(bool json)
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", "environment-synthetic-key");
        Write(Path.Combine(CodexHome, "config.toml"), "broken = [");
        Write(Path.Combine(CodexHome, ".env"), "broken");
        await AssertReadOnlyAsync(CreateApplication("environment-synthetic-key", HttpStatusCode.OK, null), Options(json), ExitCodes.Success, 1);
        AssertOutput(json);
        Assert.Equal(0, prompts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Usage_PromptedKeyWithoutInstalledClient_DoesNotCreateConfiguration(bool json)
    {
        await AssertReadOnlyAsync(CreateApplication("prompt-synthetic-key", HttpStatusCode.OK, null), Options(json), ExitCodes.Success, 1);
        Assert.Equal(1, prompts);
        Assert.Empty(Directory.GetFiles(Home, "*", SearchOption.AllDirectories));
        AssertOutput(json);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Usage_SavedKeyRequiresMatchingEndpoint(bool matches)
    {
        SaveCodex(matches);
        var options = Options(true) with { NoPrompt = true };
        await AssertReadOnlyAsync(CreateApplication("saved-synthetic-key", HttpStatusCode.OK, null), options, matches ? ExitCodes.Success : ExitCodes.ConfigurationFailure, matches ? 1 : 0);
        Assert.Equal(0, prompts);
        if (matches)
        {
            AssertOutput(true);
        }
        else
        {
            Assert.Equal(string.Empty, output.ToString());
            Assert.DoesNotContain("saved-synthetic-key", errors.ToString());
        }
    }

    [Fact]
    public async Task Usage_NoPromptWithoutSavedKey_DoesNotRequestCredentialOrNetwork()
    {
        await AssertReadOnlyAsync(CreateApplication("unused-key", HttpStatusCode.OK, null), Options(true) with { NoPrompt = true }, ExitCodes.ConfigurationFailure, 0);
        Assert.Equal(0, prompts);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Fact]
    public async Task Usage_EnvironmentKeyRetainsPriorityOverSavedKey()
    {
        SaveCodex(true);
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", "environment-synthetic-key");
        await AssertReadOnlyAsync(CreateApplication("environment-synthetic-key", HttpStatusCode.OK, null), Options(true), ExitCodes.Success, 1);
        Assert.Equal(0, prompts);
    }

    [Theory]
    [InlineData(404, "UsageUnsupported")]
    [InlineData(405, "UsageUnsupported")]
    [InlineData(401, "HttpStatus")]
    [InlineData(429, "HttpStatus")]
    [InlineData(500, "HttpStatus")]
    [InlineData(200, "UsageShape")]
    public async Task Usage_BadResponse_ReportsSafeDiagnosticAndLeavesClientUnchanged(int status, string code)
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", "environment-synthetic-key");
        SaveCodex(true);
        await AssertReadOnlyAsync(CreateApplication("environment-synthetic-key", (HttpStatusCode)status, "PRIVATE_BODY environment-synthetic-key"), Options(true), ExitCodes.EndpointFailure, 1);
        var reportPath = Assert.Single(Directory.GetFiles(Path.Combine(root, "reports"), "diagnostic.txt", SearchOption.AllDirectories));
        var report = File.ReadAllText(reportPath);
        Assert.Contains("Stage: UsageEndpoint", report);
        Assert.Contains("Code: " + code, report);
        Assert.DoesNotContain("PRIVATE_BODY", report + errors);
        Assert.DoesNotContain("environment-synthetic-key", report + errors);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Usage_ResponseEchoesKey_RedactsTextAndJson(bool json)
    {
        const string key = "environment-synthetic-key";
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", key);
        var body = JsonSerializer.Serialize(new { limits = new[] { new { source = "api_key_limit", model_filter = key, remaining_value = 0 } } });
        await AssertReadOnlyAsync(CreateApplication(key, HttpStatusCode.OK, body), Options(json), ExitCodes.Success, 1);
        Assert.DoesNotContain(key, output.ToString() + errors);
        Assert.Contains("[REDACTED]", output.ToString());
        if (json)
        {
            using var document = JsonDocument.Parse(output.ToString());
            Assert.Equal("[REDACTED]", document.RootElement.GetProperty("limits")[0].GetProperty("model_filter").GetString());
        }
    }

    [Fact]
    public async Task Usage_Summary_UsesPersonalLimitAndLocalReset()
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", "environment-synthetic-key");
        const string body = """{"limits":[{"limit_type":"cost_usd","limit_window":"weekly","max_value":10000000,"current_value":85945,"remaining_value":9914055,"reset_at":"2026-09-30T07:37:47Z","source":"api_key_limit"}]}""";
        await AssertReadOnlyAsync(CreateApplication("environment-synthetic-key", HttpStatusCode.OK, body), Options(false) with { NoPrompt = true, Summary = true }, ExitCodes.Success, 1);
        var reset = new DateTimeOffset(2026, 9, 30, 7, 37, 47, TimeSpan.Zero).ToLocalTime();
        Assert.Equal($"Использовано: 0,86% из 100%.{Environment.NewLine}Сброс: {reset:dd.MM.yyyy} в {reset:HH:mm} (время компьютера).{Environment.NewLine}", output.ToString());
        Assert.Equal(0, prompts);
    }

    private CommandOptions Options(bool json)
    {
        return CommandLineParser.Parse(["usage", "--url", "https://example.test/team/v1", "--codex-home", CodexHome]) with { Json = json };
    }

    private InstallerApplication CreateApplication(string expectedKey, HttpStatusCode status, string? body)
    {
        var handler = new FakeHttpMessageHandler(request =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://example.test/team/v1/usage", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(expectedKey, request.Headers.Authorization?.Parameter);
            Assert.Null(request.Content);
            return new HttpResponseMessage(status) { Content = new StringContent(body ?? """{"request_count":5,"limits":[{"source":"api_key_limit","remaining_value":0}]}""") };
        });
        var checker = new CodexProcessChecker(() => { checks++; throw new Xunit.Sdk.XunitException("Usage must not inspect processes."); });
        return new InstallerApplication(new CodexLbClient(new HttpClient(handler)), () => { prompts++; return "prompt-synthetic-key"; }, new InvocationDiagnostics(errors, Path.Combine(root, "reports")), checker, codexPluginInstaller);
    }

    private async Task AssertReadOnlyAsync(InstallerApplication application, CommandOptions options, int expectedExit, int expectedRequests)
    {
        var files = Directory.GetFiles(Home, "*", SearchOption.AllDirectories);
        var directories = Directory.GetDirectories(Home, "*", SearchOption.AllDirectories).Order().ToArray();
        foreach (var path in files)
        {
            File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        var bytes = files.ToDictionary(path => path, File.ReadAllBytes);
        var times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
        var modes = OperatingSystem.IsWindows() ? null : files.ToDictionary(path => path, File.GetUnixFileMode);
        Assert.Equal(expectedExit, await application.RunAsync(options, CancellationToken.None));
        Assert.Equal(expectedRequests, requests);
        Assert.Equal(0, checks);
        Assert.Equal(0, codexPluginInstaller.InstallCalls + codexPluginInstaller.UninstallCalls);
        Assert.Equal(files.Order(), Directory.GetFiles(Home, "*", SearchOption.AllDirectories).Order());
        Assert.Equal(directories, Directory.GetDirectories(Home, "*", SearchOption.AllDirectories).Order());
        foreach (var path in files)
        {
            Assert.Equal(bytes[path], File.ReadAllBytes(path));
            Assert.Equal(times[path], File.GetLastWriteTimeUtc(path));
            if (!OperatingSystem.IsWindows() && modes is not null)
            {
                Assert.Equal(modes[path], File.GetUnixFileMode(path));
            }
        }
    }

    private void AssertOutput(bool json)
    {
        Assert.Equal(string.Empty, errors.ToString());
        if (json)
        {
            using var document = JsonDocument.Parse(output.ToString());
            Assert.Equal(5, document.RootElement.GetProperty("request_count").GetInt64());
            Assert.Equal(0, document.RootElement.GetProperty("limits")[0].GetProperty("remaining_value").GetInt64());
        }
        else
        {
            Assert.Contains("Запросы: 5", output.ToString());
            Assert.Contains("осталось: 0", output.ToString());
        }
    }

    private void SaveCodex(bool matches)
    {
        Write(Path.Combine(CodexHome, "config.toml"), new CodexConfigEditor().Apply(string.Empty, new Uri(matches ? "https://example.test/team/backend-api/codex" : "https://other.example.test/backend-api/codex"), null));
        Write(Path.Combine(CodexHome, ".env"), new CodexEnvEditor().Apply(string.Empty, "saved-synthetic-key"));
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        Console.SetOut(originalOutput);
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", originalKey);
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "usage-tests-"), root);
        Directory.Delete(root, true);
    }
}
