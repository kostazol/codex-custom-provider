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
public sealed class InstallerApplicationTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(), "desktop-command-" + Guid.NewGuid().ToString("N"));
    private readonly string? originalKey = Environment.GetEnvironmentVariable("CODEXLB_API_KEY");
    private readonly TextWriter originalOutput = Console.Out;
    private readonly StringWriter output = new();
    private readonly StringWriter errors = new();
    private readonly NoopCodexPluginInstaller codexPluginInstaller = new();
    private int requests;
    private int prompts;

    public InstallerApplicationTests()
    {
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", null);
        Console.SetOut(output);
        Directory.CreateDirectory(home);
    }

    [Theory]
    [InlineData("install")]
    [InlineData("repair")]
    public async Task DefaultCommand_ConfiguresDesktopAndLegacyCommandPlugin(string command)
    {
        var options = Options(command);
        var application = CreateApplication(_ => Models("native-model"));
        Assert.Equal(ExitCodes.Success, await application.RunAsync(options, CancellationToken.None));
        var config = File.ReadAllText(Path.Combine(home, "config.toml"));
        Assert.Contains("https://provider.example/backend-api/codex", config);
        Assert.Contains("model_provider = \"codex-lb\"", config);
        Assert.DoesNotContain("model =", config);
        Assert.DoesNotContain("model_reasoning_effort =", config);
        Assert.Equal("prompt-synthetic-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Path.Combine(home, ".env"))));
        Assert.Equal(1, requests);
        Assert.Equal(1, prompts);
        Assert.Equal(1, codexPluginInstaller.InstallCalls);
        Assert.Contains("Codex настроен.", output.ToString());
    }

    [Fact]
    public async Task Install_PreservesPreferencesAndDoesNotRequireExistingModelInCatalog()
    {
        File.WriteAllText(Path.Combine(home, "config.toml"), "model = \"saved-native-model\"\nmodel_reasoning_effort = \"high\"\nother = \"keep\"\n");
        var application = CreateApplication(_ => Models("different-model"));
        Assert.Equal(ExitCodes.Success, await application.RunAsync(Options("install"), CancellationToken.None));
        var config = File.ReadAllText(Path.Combine(home, "config.toml"));
        Assert.Contains("model = \"saved-native-model\"", config);
        Assert.Contains("model_reasoning_effort = \"high\"", config);
        Assert.Contains("other = \"keep\"", config);
    }

    [Fact]
    public async Task Install_ExplicitModelAndReasoningFollowServerCatalog()
    {
        var options = Options("install") with { Model = "custom-native-fast", ReasoningEffort = "xhigh" };
        var application = CreateApplication(_ => Models("custom-native-fast"));
        Assert.Equal(ExitCodes.Success, await application.RunAsync(options, CancellationToken.None));
        var config = File.ReadAllText(Path.Combine(home, "config.toml"));
        Assert.Contains("model = \"custom-native-fast\"", config);
        Assert.Contains("model_reasoning_effort = \"xhigh\"", config);
    }

    [Fact]
    public async Task Install_NoActivatePreservesSelectedProviderAndPreferences()
    {
        File.WriteAllText(Path.Combine(home, "config.toml"), "model_provider = \"current-provider\"\nmodel = \"current-model\"\nmodel_reasoning_effort = \"low\"\n");
        var options = Options("install") with { NoActivate = true, Model = "custom-model", ReasoningEffort = "high" };
        var application = CreateApplication(_ => Models("custom-model"));
        Assert.Equal(ExitCodes.Success, await application.RunAsync(options, CancellationToken.None));
        var config = File.ReadAllText(Path.Combine(home, "config.toml"));
        Assert.Contains("model_provider = \"current-provider\"", config);
        Assert.Contains("model = \"current-model\"", config);
        Assert.Contains("model_reasoning_effort = \"low\"", config);
        Assert.Contains("[model_providers.codex-lb]", config);
    }

    [Theory]
    [InlineData("install", true)]
    [InlineData("repair", true)]
    [InlineData("uninstall", true)]
    [InlineData("install", false)]
    [InlineData("repair", false)]
    [InlineData("uninstall", false)]
    public async Task MutatingCommands_BlockBeforeCredentialsNetworkOrWrites(string command, bool running)
    {
        var checker = new CodexProcessChecker(() => [new(running ? "codex" : "", running ? true : null)]);
        var application = CreateApplication(_ => throw new Xunit.Sdk.XunitException("Network must not run."), checker);
        Assert.Equal(ExitCodes.ConfigurationFailure, await application.RunAsync(Options(command), CancellationToken.None));
        Assert.Equal(0, requests);
        Assert.Equal(0, prompts);
        Assert.Equal(0, codexPluginInstaller.InstallCalls + codexPluginInstaller.UninstallCalls);
        Assert.False(File.Exists(Path.Combine(home, "config.toml")));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Install_RechecksProcessesAfterValidationBeforeWriting(int blockedCheck)
    {
        var checks = 0;
        var checker = new CodexProcessChecker(() => ++checks == blockedCheck ? [new("codex", true)] : []);
        var application = CreateApplication(_ => Models("native-model"), checker);
        Assert.Equal(ExitCodes.ConfigurationFailure, await application.RunAsync(Options("install"), CancellationToken.None));
        Assert.Equal(blockedCheck, checks);
        Assert.Equal(1, requests);
        Assert.False(File.Exists(Path.Combine(home, "config.toml")));
        Assert.Equal(0, codexPluginInstaller.InstallCalls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(503)]
    public async Task EndpointFailure_PreservesFilesBeforeConfiguration(int status)
    {
        var config = "model = \"keep\"\n";
        var env = "OTHER=\"keep\"\n";
        File.WriteAllText(Path.Combine(home, "config.toml"), config);
        File.WriteAllText(Path.Combine(home, ".env"), env);
        var application = CreateApplication(_ => new HttpResponseMessage((HttpStatusCode)status));
        Assert.Equal(ExitCodes.EndpointFailure, await application.RunAsync(Options("install"), CancellationToken.None));
        Assert.Equal(config, File.ReadAllText(Path.Combine(home, "config.toml")));
        Assert.Equal(env, File.ReadAllText(Path.Combine(home, ".env")));
        Assert.Equal(0, codexPluginInstaller.InstallCalls);
    }

    [Fact]
    public async Task MissingExplicitModel_FailsBeforeWrites()
    {
        var application = CreateApplication(_ => Models("other-model"));
        Assert.Equal(ExitCodes.EndpointFailure, await application.RunAsync(Options("install") with { Model = "missing-model" }, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(home, "config.toml")));
        Assert.Equal(0, codexPluginInstaller.InstallCalls);
    }

    [Fact]
    public async Task Uninstall_RestoresOriginalConfigurationAndRemovesLegacyPlugin()
    {
        var config = "model_provider = \"previous\"\nmodel = \"previous-model\"\n";
        var env = "OTHER=\"previous\"\n";
        File.WriteAllText(Path.Combine(home, "config.toml"), config);
        File.WriteAllText(Path.Combine(home, ".env"), env);
        var application = CreateApplication(_ => Models("native-model"));
        Assert.Equal(ExitCodes.Success, await application.RunAsync(Options("install"), CancellationToken.None));
        Assert.Equal(ExitCodes.Success, await application.RunAsync(Options("uninstall"), CancellationToken.None));
        Assert.Equal(config, File.ReadAllText(Path.Combine(home, "config.toml")));
        Assert.Equal(env, File.ReadAllText(Path.Combine(home, ".env")));
        Assert.Equal(1, codexPluginInstaller.UninstallCalls);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData("status", 0)]
    [InlineData("doctor", 1)]
    public async Task ReadOnlyCommands_DoNotRequireStoppedDesktop(string command, int expectedRequests)
    {
        new CodexConfigurator(processChecker: new CodexProcessChecker(() => [])).Configure(home, new Uri("https://provider.example/backend-api/codex"), "saved-synthetic-key");
        var before = Directory.GetFiles(home, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var checker = new CodexProcessChecker(() => throw new Xunit.Sdk.XunitException("Read-only command must not inspect processes."));
        var application = CreateApplication(_ => Models("native-model"), checker);
        Assert.Equal(ExitCodes.Success, await application.RunAsync(Options(command), CancellationToken.None));
        Assert.Equal(expectedRequests, requests);
        Assert.Equal(0, prompts);
        foreach (var file in before)
        {
            Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        }
    }

    private CommandOptions Options(string command)
    {
        return CommandLineParser.Parse([command], "https://provider.example") with { CodexHome = home };
    }

    private InstallerApplication CreateApplication(Func<HttpRequestMessage, HttpResponseMessage> response, ICodexProcessChecker? codexProcessChecker = null)
    {
        var handler = new FakeHttpMessageHandler(request =>
        {
            requests++;
            Assert.Equal("https://provider.example/v1/models", request.RequestUri?.AbsoluteUri);
            return response(request);
        });
        var diagnostics = new InvocationDiagnostics(errors, Path.Combine(home, "reports"));
        return new InstallerApplication(new CodexLbClient(new HttpClient(handler)), () => { prompts++; return "prompt-synthetic-key"; }, diagnostics, codexProcessChecker ?? new CodexProcessChecker(() => []), codexPluginInstaller);
    }

    private static HttpResponseMessage Models(string model)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { id = model } } })) };
    }

    public void Dispose()
    {
        Console.SetOut(originalOutput);
        Environment.SetEnvironmentVariable("CODEXLB_API_KEY", originalKey);
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "desktop-command-"), home);
        Directory.Delete(home, true);
    }
}
