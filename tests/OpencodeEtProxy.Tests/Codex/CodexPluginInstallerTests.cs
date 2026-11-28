using System.Diagnostics;
using System.Text.Json.Nodes;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Processes;

namespace OpencodeEtProxy.Tests.Codex;

[Collection("Codex environment")]
public sealed class CodexPluginInstallerTests
{
    [Fact]
    public async Task RemoveForResetAsync_CatalogEntryAlreadyRemovedFinishesOwnedCleanupAndIsIdempotent()
    {
        var profile = Path.Combine(Path.GetTempPath(), "luna-legacy-reset-" + Guid.NewGuid().ToString("N"));
        var runner = new RecordingRunner();
        var installer = new CodexPluginInstaller(profile, Path.Combine(profile, "unused.exe"), runner, ["isolated-cli"], new RecordingTruster());
        Directory.CreateDirectory(Path.Combine(installer.PluginDirectory, "scripts"));
        Directory.CreateDirectory(Path.GetDirectoryName(installer.MarketplacePath)!);
        File.WriteAllText(installer.MarketplacePath, "{\"name\":\"personal\",\"plugins\":[{\"name\":\"other\"}]}");
        File.WriteAllText(Path.Combine(installer.PluginDirectory, ".opencode-et-proxy-plugin.json"), "{\"owner\":\"OpencodeEtProxy\",\"version\":1}");
        File.WriteAllText(Path.Combine(installer.PluginDirectory, "scripts", "limits.ps1"), "owned script");
        var unknown = Path.Combine(installer.PluginDirectory, "my-notes.txt");
        File.WriteAllText(unknown, "preserve");
        var catalogBefore = File.ReadAllBytes(installer.MarketplacePath);
        try
        {
            await installer.RemoveForResetAsync(Path.Combine(profile, "codex-home"), CancellationToken.None);
            await installer.RemoveForResetAsync(Path.Combine(profile, "codex-home"), CancellationToken.None);

            Assert.Equal([unknown], Directory.GetFiles(installer.PluginDirectory, "*", SearchOption.AllDirectories));
            Assert.Equal("preserve", File.ReadAllText(unknown));
            Assert.Equal(catalogBefore, File.ReadAllBytes(installer.MarketplacePath));
            Assert.Empty(runner.Commands);
        }
        finally
        {
            Assert.Equal(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(Path.GetFullPath(profile)), StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith("luna-legacy-reset-", Path.GetFileName(profile));
            Directory.Delete(profile, true);
        }
    }

    [Fact]
    public async Task InstallAndUninstall_AreGlobalAndIndependentOfOriginalExecutable()
    {
        var profile = Path.Combine(Path.GetTempPath(), "plugin test " + Guid.NewGuid().ToString("N"));
        var binary = Path.Combine(profile, "download", "OpencodeEtProxy.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(binary)!);
        File.WriteAllText(binary, "bundled executable");
        var runner = new RecordingRunner();
        var truster = new RecordingTruster();
        var installer = new CodexPluginInstaller(profile, binary, runner, hookTruster: truster);
        Directory.CreateDirectory(Path.GetDirectoryName(installer.MarketplacePath)!);
        File.WriteAllText(installer.MarketplacePath, """
            {"name":"personal","interface":{"displayName":"Mine"},"plugins":[{"name":"other","source":{"source":"local","path":"./plugins/other"},"policy":{"installation":"AVAILABLE","authentication":"ON_USE"},"category":"Productivity"}]}
            """);
        try
        {
            await installer.InstallAsync(null, new Uri("https://example.test/v1"), CancellationToken.None);
            File.Delete(binary);
            Assert.Equal("bundled executable", File.ReadAllText(Path.Combine(installer.PluginDirectory, "bin", "OpencodeEtProxy.exe")));
            var script = File.ReadAllText(Path.Combine(installer.PluginDirectory, "scripts", "limits.ps1"));
            Assert.Contains("usage --no-prompt --client codex", script);
            Assert.Contains("https://example.test/v1", script);
            Assert.Contains("--summary", script);
            Assert.Contains("codex-lb-limits", File.ReadAllText(Path.Combine(installer.PluginDirectory, "skills", "codex-lb-limits", "SKILL.md")));
            var hookConfig = JsonNode.Parse(File.ReadAllText(Path.Combine(installer.PluginDirectory, "hooks", "hooks.json")))!;
            Assert.Contains("${PLUGIN_ROOT}/hooks/usage-hook.ps1", (string)hookConfig["hooks"]!["UserPromptSubmit"]![0]!["hooks"]![0]!["command"]!);
            var windowsCommand = (string)hookConfig["hooks"]!["UserPromptSubmit"]![0]!["hooks"]![0]!["commandWindows"]!;
            Assert.DoesNotContain('"', windowsCommand);
            Assert.DoesNotContain("__ENCODED_WINDOWS_COMMAND__", windowsCommand);
            Assert.Contains("$env:PLUGIN_ROOT", System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(windowsCommand.Split(' ').Last())));
            var hookScript = File.ReadAllText(Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1"));
            Assert.Contains("https://example.test/v1", hookScript);
            Assert.Contains("usage --no-prompt --client codex", hookScript);
            Assert.Contains("decision = 'block'", hookScript);
            Assert.Contains("--summary", hookScript);
            Assert.DoesNotContain("__ENDPOINT__", hookScript);
            Assert.DoesNotContain("__CODEX_HOME__", hookScript);
            var pluginManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(installer.PluginDirectory, ".codex-plugin", "plugin.json")))!;
            Assert.Equal("codex-lb-limits", (string?)pluginManifest["interface"]!["defaultPrompt"]![0]);
            Assert.Null(pluginManifest["hooks"]); // Discovered from hooks/hooks.json by Codex.
            if (OperatingSystem.IsWindows())
            {
                var hookPath = Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1");
                Assert.Equal("", RunHook(hookPath, "обычный вопрос"));
                var reply = JsonNode.Parse(RunHook(hookPath, "codex-lb-limits"))!;
                Assert.Equal("block", (string?)reply["decision"]);
                Assert.Contains("лимит", (string?)reply["reason"]);
                Assert.Equal((string?)reply["reason"], (string?)reply["systemMessage"]);
                var viaCodexShell = JsonNode.Parse(RunHookThroughCodexWindowsShell(windowsCommand, installer.PluginDirectory))!;
                Assert.Equal("block", (string?)viaCodexShell["decision"]);
            }
            Assert.Equal(["add"], runner.Commands);
            Assert.Equal(1, truster.Calls);
            var marketplace = JsonNode.Parse(File.ReadAllText(installer.MarketplacePath))!;
            Assert.Equal(2, marketplace["plugins"]!.AsArray().Count);

            var userFile = Path.Combine(installer.PluginDirectory, "my-notes.txt");
            File.WriteAllText(userFile, "keep me");

            await installer.UninstallAsync(null, CancellationToken.None);
            Assert.Equal("keep me", File.ReadAllText(userFile));
            Assert.Equal([userFile], Directory.GetFiles(installer.PluginDirectory, "*", SearchOption.AllDirectories));
            Assert.Equal(["add", "remove"], runner.Commands);
            marketplace = JsonNode.Parse(File.ReadAllText(installer.MarketplacePath))!;
            Assert.Equal("Mine", (string?)marketplace["interface"]!["displayName"]);
            Assert.Equal("other", (string?)marketplace["plugins"]![0]!["name"]);
        }
        finally
        {
            Directory.Delete(profile, true);
        }
    }

    [Fact]
    public async Task CustomMarketplace_OnlyInterceptsItsOwnPluginMention()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var profile = Path.Combine(Path.GetTempPath(), "plugin-marketplace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var binary = Path.Combine(profile, "OpencodeEtProxy.exe");
        File.WriteAllText(binary, "test binary");
        var runner = new RecordingRunner { ExpectedPluginId = "codex-lb-limits@custom-team_42" };
        var truster = new RecordingTruster();
        var installer = new CodexPluginInstaller(profile, binary, runner, hookTruster: truster);
        Directory.CreateDirectory(Path.GetDirectoryName(installer.MarketplacePath)!);
        File.WriteAllText(installer.MarketplacePath, """{"name":"custom-team_42","plugins":[]}""");
        try
        {
            await installer.InstallAsync(null, new Uri("https://example.test/v1/"), CancellationToken.None);
            Assert.Equal("codex-lb-limits@custom-team_42", truster.LastPluginId);
            var hookPath = Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1");
            var result = JsonNode.Parse(RunHook(hookPath, "[@Limits](plugin://codex-lb-limits@custom-team_42)"))!;
            Assert.Equal("block", (string?)result["decision"]);
            Assert.Equal("", RunHook(hookPath, "[@Limits](plugin://codex-lb-limits@personal)"));
            Assert.Equal("", RunHook(hookPath, "[@Limits](plugin://codex-lb-limits@another-marketplace)"));
            Assert.DoesNotContain("__PLUGIN_ID__", File.ReadAllText(hookPath));
        }
        finally
        {
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "plugin-marketplace-"), profile);
            Directory.Delete(profile, true);
        }
    }

    [Fact]
    public async Task Install_UsesPathCliWhenDesktopCliFails_AndNeverSurfacesRawCliOutput()
    {
        var profile = Path.Combine(Path.GetTempPath(), "plugin-fallback-" + Guid.NewGuid().ToString("N"));
        var binary = Path.Combine(profile, "OpencodeEtProxy.exe");
        Directory.CreateDirectory(profile);
        File.WriteAllText(binary, "test binary");
        try
        {
            var runner = new RecordingRunner(path => path == "desktop-codex.exe" ? new ProcessResult(1, "", "permission denied; sk-private") : new ProcessResult(0, "", ""));
            var truster = new RecordingTruster();
            var installer = new CodexPluginInstaller(profile, binary, runner, ["desktop-codex.exe", "codex.cmd"], truster);
            await installer.InstallAsync(null, new Uri("https://example.test/v1"), CancellationToken.None);
            Assert.Equal(["desktop-codex.exe", "codex.cmd"], runner.Executables);
            Assert.Equal("codex.cmd", truster.LastExecutable);

            var failedRunner = new RecordingRunner(_ => new ProcessResult(1, "sk-private", "permission denied; sk-private"));
            installer = new CodexPluginInstaller(profile, binary, failedRunner, ["desktop-codex.exe", "codex.cmd"], truster);
            var error = await Assert.ThrowsAsync<CodexPluginCommandException>(() => installer.InstallAsync(null, new Uri("https://example.test/v1"), CancellationToken.None));
            Assert.Equal(2, error.Attempts.Count);
            Assert.Contains("PermissionDenied", string.Join(" ", error.Attempts));
            Assert.DoesNotContain("sk-private", error.Message + string.Join(" ", error.Attempts));
        }
        finally
        {
            Directory.Delete(profile, true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FailedInstall_RestoresSourceMarketplaceAndConfig(bool previouslyInstalled, bool trustFailure)
    {
        var profile = Path.Combine(Path.GetTempPath(), "plugin-rollback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var binary = Path.Combine(profile, "OpencodeEtProxy.exe");
        File.WriteAllText(binary, "test binary");
        var home = Path.Combine(profile, "codex");
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "config.toml"), "model = \"keep-model\"\n");
        try
        {
            if (previouslyInstalled)
                await new CodexPluginInstaller(profile, binary, new RecordingRunner(), hookTruster: new RecordingTruster()).InstallAsync(home, new Uri("https://example.test/v1/"), CancellationToken.None);
            var before = Directory.GetFiles(profile, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            var failedRunner = new RecordingRunner(_ => new ProcessResult(trustFailure ? 0 : 1, "", "unsupported command"));
            var installer = new CodexPluginInstaller(profile, binary, failedRunner, ["fake-cli"], trustFailure ? new FailingTruster() : new RecordingTruster());
            if (trustFailure)
                await Assert.ThrowsAsync<InvalidOperationException>(() => installer.InstallAsync(home, new Uri("https://other.test/v1/"), CancellationToken.None));
            else
                await Assert.ThrowsAsync<CodexPluginCommandException>(() => installer.InstallAsync(home, new Uri("https://other.test/v1/"), CancellationToken.None));
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(profile, "*", SearchOption.AllDirectories).Order());
            foreach (var file in before) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        }
        finally { Directory.Delete(profile, true); }
    }

    [Fact]
    public async Task FailedUninstall_RestoresFilesMarketplaceAndTrustBeforeRetry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var profile = Path.Combine(Path.GetTempPath(), "plugin-uninstall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var binary = Path.Combine(profile, "OpencodeEtProxy.exe");
        File.WriteAllText(binary, "test binary");
        var home = Path.Combine(profile, "codex");
        Directory.CreateDirectory(home);
        var runner = new RecordingRunner(null);
        var installer = new CodexPluginInstaller(profile, binary, runner, ["fake-cli"], new RecordingTruster());
        var readOnlyFile = Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(installer.MarketplacePath)!);
            File.WriteAllText(installer.MarketplacePath, """{"name":"personal","plugins":[{"name":"other","source":{"source":"local","path":"./plugins/other"}}]}""");
            await installer.InstallAsync(home, new Uri("https://example.test/v1/"), CancellationToken.None);
            var configPath = Path.Combine(home, "config.toml");
            File.WriteAllText(configPath, """
                model = "keep-model"
                [hooks.state."codex-lb-limits@personal:hooks/hooks.json:UserPromptSubmit:0:0"]
                trusted_hash = "own-hash"

                [hooks.state."other@personal:hooks/hooks.json:UserPromptSubmit:0:0"]
                trusted_hash = "foreign-hash"
                """);
            var userFile = Path.Combine(installer.PluginDirectory, "my-notes.txt");
            File.WriteAllText(userFile, "keep me");
            var before = Directory.GetFiles(profile, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            File.SetAttributes(readOnlyFile, File.GetAttributes(readOnlyFile) | FileAttributes.ReadOnly);
            var error = await Record.ExceptionAsync(() => installer.UninstallAsync(home, CancellationToken.None));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(["add", "remove", "add"], runner.Commands);
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(profile, "*", SearchOption.AllDirectories).Order());
            foreach (var file in before)
            {
                Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
            }

            Assert.True((File.GetAttributes(readOnlyFile) & FileAttributes.ReadOnly) != 0);
            File.SetAttributes(readOnlyFile, FileAttributes.Normal);
            await installer.UninstallAsync(home, CancellationToken.None);
            Assert.Equal(["add", "remove", "add", "remove"], runner.Commands);
            Assert.Equal([userFile], Directory.GetFiles(installer.PluginDirectory, "*", SearchOption.AllDirectories));
            Assert.Contains("foreign-hash", File.ReadAllText(configPath));
            Assert.DoesNotContain("own-hash", File.ReadAllText(configPath));
            var marketplace = JsonNode.Parse(File.ReadAllText(installer.MarketplacePath))!;
            Assert.Equal("other", (string?)Assert.Single(marketplace["plugins"]!.AsArray())!["name"]);
        }
        finally
        {
            if (File.Exists(readOnlyFile))
            {
                File.SetAttributes(readOnlyFile, FileAttributes.Normal);
            }

            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "plugin-uninstall-"), profile);
            Directory.Delete(profile, true);
        }
    }

    [Fact]
    public async Task ModifiedPluginFiles_StopRepairAndUninstallBeforeCliChanges()
    {
        var profile = Path.Combine(Path.GetTempPath(), "plugin-conflict-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var binary = Path.Combine(profile, "OpencodeEtProxy.exe");
        File.WriteAllText(binary, "test binary");
        var runner = new RecordingRunner();
        var installer = new CodexPluginInstaller(profile, binary, runner, hookTruster: new RecordingTruster());
        try
        {
            await installer.InstallAsync(null, new Uri("https://example.test/v1/"), CancellationToken.None);
            var hook = Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1");
            File.AppendAllText(hook, "\n# user change");
            var changed = File.ReadAllBytes(hook);
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(null, new Uri("https://example.test/v1/"), CancellationToken.None));
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.UninstallAsync(null, CancellationToken.None));
            Assert.Equal(["add"], runner.Commands);
            Assert.Equal(changed, File.ReadAllBytes(hook));
        }
        finally { Directory.Delete(profile, true); }
    }

    [Theory]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@personal)", true)]
    [InlineData("[codex-lb limits](plugin://codex-lb-limits@personal)", true)]
    [InlineData("  [@Лимиты API](plugin://codex-lb-limits@personal)\r\n", true)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@personal) codex-lb-limits", true)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@personal) /codex-lb-limits", true)]
    [InlineData("", false)]
    [InlineData("обычный вопрос", false)]
    [InlineData("[@codex-lb limits](plugin://another-plugin@personal)", false)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits-extra@personal)", false)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@other)", false)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@personal/path)", false)]
    [InlineData("`[@codex-lb limits](plugin://codex-lb-limits@personal)`", false)]
    [InlineData("Расскажи о [@codex-lb limits](plugin://codex-lb-limits@personal)", false)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@personal) удали плагин", false)]
    [InlineData("[@codex-lb limits](plugin://codex-lb-limits@personal) [@other](plugin://other@personal)", false)]
    public async Task Hook_OnlyInterceptsExplicitLimitsRequests(string prompt, bool intercepted)
    {
        if (!OperatingSystem.IsWindows()) return;
        var profile = Path.Combine(Path.GetTempPath(), "plugin-mention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var binary = Path.Combine(profile, "OpencodeEtProxy.exe");
        File.WriteAllText(binary, "test binary");
        var installer = new CodexPluginInstaller(profile, binary, new RecordingRunner(), hookTruster: new RecordingTruster());
        try
        {
            await installer.InstallAsync(null, new Uri("https://example.test/v1/"), CancellationToken.None);
            var output = RunHook(Path.Combine(installer.PluginDirectory, "hooks", "usage-hook.ps1"), prompt);
            if (intercepted)
            {
                var result = JsonNode.Parse(output)!;
                Assert.Equal("block", (string?)result["decision"]);
                Assert.Equal((string?)result["reason"], (string?)result["systemMessage"]);
            }
            else Assert.Equal("", output);
        }
        finally { Directory.Delete(profile, true); }
    }

    private static string RunHook(string hookPath, string prompt)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", hookPath }
            }
        };
        process.Start();
        process.StandardInput.Write(System.Text.Json.JsonSerializer.Serialize(new { hook_event_name = "UserPromptSubmit", prompt }));
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(10_000), "Hook did not finish within 10 seconds.");
        Assert.True(process.ExitCode == 0, error);
        return output.Trim();
    }

    private static string RunHookThroughCodexWindowsShell(string windowsCommand, string pluginDirectory)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Environment = { ["PLUGIN_ROOT"] = pluginDirectory },
                Arguments = "/C \"" + windowsCommand + "\""
            }
        };
        process.Start();
        process.StandardInput.WriteLine("{\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"codex-lb-limits\"}");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(10_000), "Windows hook command did not finish within 10 seconds.");
        Assert.True(process.ExitCode == 0, error);
        return output.Trim();
    }

    private sealed class RecordingRunner : IProcessRunner
    {
        private readonly Func<string, ProcessResult> result;
        public RecordingRunner(Func<string, ProcessResult>? result = null) => this.result = result ?? (_ => new ProcessResult(0, "", ""));
        public string ExpectedPluginId { get; init; } = "codex-lb-limits@personal";
        public List<string> Commands { get; } = [];
        public List<string> Executables { get; } = [];
        public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Assert.Equal("plugin", arguments[0]);
            Assert.Equal(ExpectedPluginId, arguments[2]);
            Commands.Add(arguments[1]);
            Executables.Add(executable);
            return Task.FromResult(result(executable));
        }

        public Task<int> RunInteractiveAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class RecordingTruster : ICodexHookTruster
    {
        public int Calls { get; private set; }
        public string? LastExecutable { get; private set; }
        public string? LastPluginId { get; private set; }
        public Task TrustPendingAsync(string codexExecutable, string profile, string codexHome, string expectedPluginId, CancellationToken cancellationToken)
        {
            Calls++;
            LastExecutable = codexExecutable;
            LastPluginId = expectedPluginId;
            return Task.CompletedTask;
        }
    }

    private sealed class FailingTruster : ICodexHookTruster
    {
        public Task TrustPendingAsync(string codexExecutable, string profile, string codexHome, string expectedPluginId, CancellationToken cancellationToken) => Task.FromException(new InvalidOperationException("Test trust failure."));
    }
}
