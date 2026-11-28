using System.Text;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Tests.Codex;

[Collection("Codex environment")]
public sealed class CodexConfiguratorTests : IDisposable
{
    private static readonly Uri Endpoint = new("http://localhost:8080/v1/");
    private readonly string root = Path.Combine(Path.GetTempPath(), "codex-configurator-tests", Guid.NewGuid().ToString("N"));
    private readonly CodexConfigurator configurator = CreateConfigurator();

    private string Home => Path.Combine(root, "nested", ".codex");
    private string Config => Path.Combine(Home, "config.toml");
    private string Env => Path.Combine(Home, ".env");
    private string State => Path.Combine(Home, ".OpencodeEtProxy-codex");

    private static CodexConfigurator CreateConfigurator(Action<string>? beforeWrite = null, InvocationDiagnostics? diagnostics = null)
    {
        return new CodexConfigurator(beforeWrite, diagnostics, new CodexProcessChecker(() => []));
    }

    [Fact]
    public void UseOpenAi_PreservesProviderAndKeyAndKeepsLegacyUninstallConsistent()
    {
        Directory.CreateDirectory(Home);
        const string originalConfig = "model = 'original-model'\r\nunrelated = true\r\n";
        File.WriteAllText(Config, originalConfig);
        configurator.Configure(Home, Endpoint, "saved-key", "custom-model", "high");
        var originalKey = File.ReadAllBytes(Env);

        configurator.UseOpenAi(Home);

        Assert.DoesNotContain("model_provider =", File.ReadAllText(Config));
        Assert.DoesNotContain("custom-model", File.ReadAllText(Config));
        Assert.Contains("[model_providers.codex-lb]", File.ReadAllText(Config));
        Assert.Equal(originalKey, File.ReadAllBytes(Env));
        Assert.True(configurator.Uninstall(Home));
        Assert.Equal(originalConfig.TrimEnd('\r', '\n'), File.ReadAllText(Config).TrimEnd('\r', '\n'));
        Assert.False(File.Exists(Env));
    }

    [Fact]
    public void SaveApiKey_ChangesOnlyCredentialAndKeepsLegacyUninstallConsistent()
    {
        Directory.CreateDirectory(Home);
        const string originalEnv = "OTHER_KEY='preserve'\r\nCODEXLB_API_KEY='original-key'\r\n";
        File.WriteAllText(Env, originalEnv);
        configurator.Configure(Home, Endpoint, "installed-key");
        var originalConfig = File.ReadAllBytes(Config);

        configurator.SaveApiKey(Home, "replacement-key");

        Assert.Equal(originalConfig, File.ReadAllBytes(Config));
        Assert.Equal("replacement-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Env)));
        Assert.True(configurator.Uninstall(Home));
        Assert.Equal(originalEnv, File.ReadAllText(Env));
        Assert.False(File.Exists(Config));
    }

    [Fact]
    public void Configure_CreatesMissingHomeAndUninstallRemovesCreatedFiles()
    {
        Assert.False(Directory.Exists(Home));
        configurator.Configure(Home, Endpoint, "secret", "gpt-5", "high");

        Assert.True(configurator.Status(Home, Endpoint, "gpt-5", "high"));
        Assert.Equal("secret", new CodexEnvEditor().GetApiKey(File.ReadAllText(Env)));
        Assert.True(configurator.Uninstall(Home));
        Assert.False(File.Exists(Config));
        Assert.False(File.Exists(Env));
        Assert.Empty(Directory.GetFiles(State));
        Assert.True(configurator.Uninstall(Home));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Configure_PreservesBomCrLfProvidersDotenvAndOriginalBackups(bool bom, bool finalNewline)
    {
        Directory.CreateDirectory(Home);
        var ending = finalNewline ? "\r\n" : "";
        var config = "# keep\r\nmodel='old'\r\n[model_providers.other]\r\nname = 'keep'" + ending;
        var env = "OTHER='keep' # unrelated\r\nexport CODEXLB_API_KEY = 'old' # key\r\nLAST=keep" + ending;
        File.WriteAllText(Config, config, new UTF8Encoding(bom));
        File.WriteAllText(Env, env, new UTF8Encoding(bom));
        var originalConfig = File.ReadAllBytes(Config);
        var originalEnv = File.ReadAllBytes(Env);

        configurator.Configure(Home, Endpoint, "key$\\\"", "gpt-5");
        Assert.Equal(bom, File.ReadAllBytes(Config).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(bom, File.ReadAllBytes(Env).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(finalNewline, File.ReadAllText(Config).EndsWith('\n'));
        Assert.Equal(finalNewline, File.ReadAllText(Env).EndsWith('\n'));
        Assert.DoesNotContain("\n", File.ReadAllText(Config).Replace("\r\n", ""));
        Assert.Contains("[model_providers.other]\r\nname = 'keep'", File.ReadAllText(Config));
        Assert.Contains("OTHER='keep' # unrelated\r\n", File.ReadAllText(Env));
        Assert.Equal("key$\\\"", new CodexEnvEditor().GetApiKey(File.ReadAllText(Env)));
        Assert.Equal(originalConfig, File.ReadAllBytes(Path.Combine(State, "config.original")));
        Assert.Equal(originalEnv, File.ReadAllBytes(Path.Combine(State, "env.original")));

        configurator.Configure(Home, new Uri("https://localhost:9000/v2"), "next-key", "next-model", "low");
        Assert.True(configurator.Status(Home, new Uri("https://localhost:9000/v2"), "next-model", "low"));
        Assert.Equal("next-key", new CodexEnvEditor().GetApiKey(File.ReadAllText(Env)));
        Assert.Equal(originalConfig, File.ReadAllBytes(Path.Combine(State, "config.original")));
        Assert.Equal(originalEnv, File.ReadAllBytes(Path.Combine(State, "env.original")));
        Assert.True(configurator.Uninstall(Home));
        Assert.Equal(originalConfig, File.ReadAllBytes(Config));
        Assert.Equal(originalEnv, File.ReadAllBytes(Env));
    }

    [Fact]
    public void Configure_NoOpDoesNotWriteOrCreateBackups()
    {
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        var original = Snapshot();
        var times = Directory.GetFiles(Home, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.GetLastWriteTimeUtc);
        var failOnWrite = CreateConfigurator(_ => throw new IOException("should not write"));

        failOnWrite.Configure(Home, Endpoint, "secret", "gpt-5");

        AssertSnapshot(original);
        foreach (var item in times)
        {
            Assert.Equal(item.Value, File.GetLastWriteTimeUtc(item.Key));
        }
    }

    [Fact]
    public void Configure_AlreadyMatchingUnmanagedFilesRemainUnmanaged()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, new CodexConfigEditor().Apply("", Endpoint, "gpt-5"));
        File.WriteAllText(Env, new CodexEnvEditor().Apply("", "secret"));
        CreateConfigurator(_ => throw new IOException()).Configure(Home, Endpoint, "secret", "gpt-5");
        Assert.False(Directory.Exists(State));
        Assert.True(configurator.Uninstall(Home));
        Assert.True(File.Exists(Config));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Configure_WriteFailureRollsBackNewHome(int failure)
    {
        var writes = 0;
        var failing = CreateConfigurator(_ =>
        {
            if (++writes == failure)
            {
                throw new IOException("secret must not escape");
            }
        });

        var exception = Assert.Throws<InvalidOperationException>(() => failing.Configure(Home, Endpoint, "secret", "gpt-5"));

        Assert.DoesNotContain("secret", exception.Message);
        Assert.IsType<IOException>(exception.InnerException);
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void Configure_WriteFailureRestoresExistingFilesAndState(int failure, bool installed)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "# original\r\nmodel = 'original'", new UTF8Encoding(true));
        File.WriteAllText(Env, "OTHER=value\r\nCODEXLB_API_KEY='old'", new UTF8Encoding(true));
        if (installed)
        {
            configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        }

        var original = Snapshot();
        var writes = 0;
        var failing = CreateConfigurator(_ =>
        {
            if (++writes == failure)
            {
                throw new IOException();
            }
        });

        Assert.Throws<InvalidOperationException>(() => failing.Configure(Home, new Uri("https://localhost:9000/v1"), "changed", "changed"));
        AssertSnapshot(original);
        Assert.Equal(installed, Directory.Exists(State));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Uninstall_WriteFailureRestoresInstalledFilesAndBackups(int failure)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\n");
        File.WriteAllText(Env, "OTHER=original\n");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        var original = Snapshot();
        var writes = 0;
        var failing = CreateConfigurator(_ =>
        {
            if (++writes == failure)
            {
                throw new IOException();
            }
        });

        Assert.False(failing.Uninstall(Home));
        AssertSnapshot(original);
        Assert.True(configurator.Uninstall(Home));
    }

    [Theory]
    [InlineData(".OpencodeEtProxy-codex/state.json")]
    public void Uninstall_RefusesUserEditsPreservingEverything(string relativePath)
    {
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.AppendAllText(Path.Combine(Home, relativePath), "# user edit\n");
        var original = Snapshot();

        Assert.False(configurator.Uninstall(Home));
        AssertSnapshot(original);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Uninstall_MergesAppSettingsCommentsAndEnvironment(bool bom, bool finalNewline)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\r\n", new UTF8Encoding(bom));
        File.WriteAllText(Env, "CODEXLB_API_KEY='old'\r\n", new UTF8Encoding(bom));
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        var ending = finalNewline ? "\r\n" : "";
        File.WriteAllText(Config, "# app comment\r\napp_setting = true\r\n" + File.ReadAllText(Config) + "[projects.'example']\r\ntrust_level = 'trusted'" + ending, new UTF8Encoding(bom));
        File.WriteAllText(Env, File.ReadAllText(Env) + "# user comment\r\nOTHER='keep'" + ending, new UTF8Encoding(bom));

        Assert.True(configurator.Uninstall(Home));

        var config = File.ReadAllText(Config);
        var env = File.ReadAllText(Env);
        Assert.Contains("# app comment\r\napp_setting = true\r\n", config);
        Assert.Contains("model=\"original\"\r\n", config);
        Assert.Contains("[projects.'example']\r\ntrust_level = 'trusted'" + ending, config);
        Assert.DoesNotContain("codex-lb", config);
        Assert.Equal("CODEXLB_API_KEY=\"old\"\r\n# user comment\r\nOTHER='keep'" + ending, env);
        foreach (var path in new[] { Config, Env })
        {
            Assert.Equal(bom, File.ReadAllBytes(path).AsSpan().StartsWith(Encoding.UTF8.Preamble));
            Assert.Equal(finalNewline, File.ReadAllText(path).EndsWith('\n'));
            Assert.DoesNotContain("\n", File.ReadAllText(path).Replace("\r\n", ""));
        }

        Assert.Empty(Directory.GetFiles(State));
    }

    [Fact]
    public void Uninstall_NewFilesPreserveProviderExtrasAndUnrelatedVariables()
    {
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.AppendAllText(Config, "# provider comment\ncustom = 'keep'\n[model_providers.other]\nname = 'other'\n");
        File.AppendAllText(Env, "# env comment\nOTHER=keep\n");

        Assert.True(configurator.Uninstall(Home));

        Assert.Equal("[model_providers.codex-lb]\n# provider comment\ncustom = 'keep'\n[model_providers.other]\nname = 'other'\n", File.ReadAllText(Config));
        Assert.Equal("# env comment\nOTHER=keep\n", File.ReadAllText(Env));
        Assert.True(configurator.Uninstall(Home));
    }

    [Theory]
    [InlineData("model", "gpt-5", "user-model")]
    [InlineData("model_providers.codex-lb.base_url", "http://localhost:8080/v1", "https://user.example/v1")]
    [InlineData("CODEXLB_API_KEY", "secret", "user-secret")]
    public void Uninstall_PartialConflictsAreSafeOnRetryAndReportOnlyFields(string field, string installed, string user)
    {
        using var output = new StringWriter();
        var diagnostics = new OpencodeEtProxy.Diagnostics.InvocationDiagnostics(output, Path.Combine(root, "diagnostics"));
        var tracked = CreateConfigurator(diagnostics: diagnostics);
        tracked.Configure(Home, Endpoint, "secret", "gpt-5");
        var path = field == "CODEXLB_API_KEY" ? Env : Config;
        File.WriteAllText(path, File.ReadAllText(path).Replace(installed, user));

        Assert.False(tracked.Uninstall(Home));
        Assert.Contains(user, File.ReadAllText(path));
        Assert.True(File.Exists(Path.Combine(State, "state.json")));
        var partial = Snapshot();
        Assert.False(tracked.Uninstall(Home));
        AssertSnapshot(partial);
        Assert.Contains(field, output.ToString());
        Assert.Contains(path, output.ToString());
        Assert.DoesNotContain(user, output.ToString());
        Assert.DoesNotContain("env.original", output.ToString());
        var report = File.ReadAllText(diagnostics.ReportPath ?? throw new InvalidOperationException());
        Assert.Contains(field, report);
        Assert.DoesNotContain(user, report);
        File.WriteAllText(path, File.ReadAllText(path).Replace(user, installed));
        Assert.True(tracked.Uninstall(Home));
        Assert.Empty(Directory.GetFiles(State));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Uninstall_MergeWriteFailureRollsBackUserEditsAndState(int failure)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\n");
        File.WriteAllText(Env, "CODEXLB_API_KEY='old'\n");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.AppendAllText(Config, "# app comment\n");
        File.AppendAllText(Env, "OTHER=keep\n");
        var snapshot = Snapshot();
        var writes = 0;
        var failing = CreateConfigurator(_ =>
        {
            if (++writes == failure)
            {
                throw new IOException();
            }
        });

        Assert.False(failing.Uninstall(Home));
        AssertSnapshot(snapshot);
        Assert.True(configurator.Uninstall(Home));
    }

    [Fact]
    public void Uninstall_UnmodifiedOwnedSnapshotsAndAlreadyRestoredFieldsDoNotConflict()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='gpt-5'\nmodel_reasoning_effort='low'\nmodel_provider='original'\n");
        File.WriteAllText(Env, "CODEXLB_API_KEY='old'\n");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.WriteAllText(Config, File.ReadAllText(Config).Replace("model='gpt-5'", "model='user'").Replace("model_reasoning_effort='low'", "model_reasoning_effort='high'").Replace("model_provider=\"codex-lb\"", "model_provider='original'"));
        File.WriteAllText(Env, "CODEXLB_API_KEY='old' # restored\nOTHER=keep\n");

        Assert.True(configurator.Uninstall(Home));
        Assert.Equal("model='user'\nmodel_reasoning_effort='high'\nmodel_provider='original'\n", File.ReadAllText(Config));
        Assert.Equal("CODEXLB_API_KEY='old' # restored\nOTHER=keep\n", File.ReadAllText(Env));
    }

    [Fact]
    public void Configure_CorruptTomlDoesNotTouchFilesOrCreateState()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model = [ secret invalid TOML");
        File.WriteAllText(Env, "OTHER=value");
        var original = Snapshot();

        var exception = Assert.Throws<InvalidOperationException>(() => configurator.Configure(Home, Endpoint, "secret", "gpt-5"));
        Assert.DoesNotContain("secret", exception.ToString());
        AssertSnapshot(original);
        Assert.False(Directory.Exists(State));
        Assert.False(configurator.Status(Home, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Configure_NoActivatePreservesSelectionAndReasoning()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='other'\nmodel_provider='other'\nmodel_reasoning_effort='low'\n");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5", "high", false);
        Assert.StartsWith("model='other'\nmodel_provider='other'\nmodel_reasoning_effort='low'\n", File.ReadAllText(Config));
        Assert.True(configurator.Status(Home, Endpoint, "gpt-5", "high", false));
        Assert.False(configurator.Status(Home, Endpoint, "gpt-5", "high"));
    }

    [Fact]
    public void Status_DetectsAbsentMissingDifferentAndMissingKey()
    {
        Assert.False(configurator.Status(Home, Endpoint, "gpt-5"));
        Assert.False(Directory.Exists(Home));
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='other'\n");
        Assert.False(configurator.Status(Home, Endpoint, "gpt-5"));
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        Assert.False(configurator.Status(Home, Endpoint, "different"));
        Assert.False(configurator.Status(Home, new Uri("https://localhost:9999"), "gpt-5"));
        File.Delete(Env);
        Assert.False(configurator.Status(Home, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Configure_SecretsAndBackupsHavePrivateUnixPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(Home);
        File.WriteAllText(Env, "CODEXLB_API_KEY=original");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(State));
        foreach (var path in Directory.GetFiles(Home, "*", SearchOption.AllDirectories))
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void ResolveHome_UsesNativeFullPathsAndDoesNotCreateDirectory()
    {
        Assert.Equal(Path.GetFullPath(Home), CodexConfigurator.ResolveHome(Home));
        Assert.Equal(Path.GetFullPath("relative-codex-home"), CodexConfigurator.ResolveHome("relative-codex-home"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"C:\Users\Codex User\.codex", CodexConfigurator.ResolveHome(@"C:\Users\Codex User\.codex"));
            Assert.Equal(@"\\server\share\.codex", CodexConfigurator.ResolveHome(@"\\server\share\.codex"));
        }

        Assert.False(Directory.Exists(Home));
    }

    [Fact]
    public void ResolveHome_PrefersOverrideThenEnvironmentThenUserProfile()
    {
        var previous = Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", Path.Combine(root, "environment"));
            Assert.Equal(Path.GetFullPath(Path.Combine(root, "environment")), CodexConfigurator.ResolveHome());
            Assert.Equal(Path.GetFullPath(Home), CodexConfigurator.ResolveHome(Home));
            Environment.SetEnvironmentVariable("CODEX_HOME", null);
            Assert.Equal(Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")), CodexConfigurator.ResolveHome());
        }
        finally
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", previous);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Status_ReportsCliDetectionAndProviderStatesWithoutSecrets(bool cliPresent)
    {
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        var previousOutput = Console.Out;
        using var output = new StringWriter();
        Directory.CreateDirectory(root);
        if (cliPresent)
        {
            var executable = Path.Combine(root, OperatingSystem.IsWindows() ? "codex.exe" : "codex");
            File.WriteAllText(executable, "");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
        }

        try
        {
            Environment.SetEnvironmentVariable("PATH", root);
            Console.SetOut(output);
            Assert.False(configurator.Status(Home, Endpoint, "gpt-5"));
            Assert.Contains(cliPresent ? "CLI found on PATH" : "CLI not found on PATH", output.ToString());
            Assert.Contains("desktop installation uncertain", output.ToString());
            Assert.Contains("config absent; provider missing", output.ToString());
            Directory.CreateDirectory(Home);
            File.WriteAllText(Config, "model='other'");
            output.GetStringBuilder().Clear();
            Assert.False(configurator.Status(Home, Endpoint, "gpt-5"));
            Assert.Contains("config present; provider missing", output.ToString());
            Environment.SetEnvironmentVariable("PATH", previousPath);
            configurator.Configure(Home, Endpoint, "never-print-this-secret", "gpt-5");
            output.GetStringBuilder().Clear();
            Assert.True(configurator.Status(Home, Endpoint, "gpt-5"));
            Assert.Contains("provider matches", output.ToString());
            Assert.False(configurator.Status(Home, Endpoint, "other"));
            Assert.Contains("provider differs", output.ToString());
            Assert.DoesNotContain("never-print-this-secret", output.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Console.SetOut(previousOutput);
        }
    }

    [Fact]
    public void Configure_AtomicRenameFailureRestoresConfigAndRemovesStateAndTemporaryFiles()
    {
        Directory.CreateDirectory(Env);
        File.WriteAllText(Config, "model='original'");
        var original = File.ReadAllBytes(Config);

        Assert.Throws<InvalidOperationException>(() => configurator.Configure(Home, Endpoint, "secret", "gpt-5"));

        Assert.Equal(original, File.ReadAllBytes(Config));
        Assert.True(Directory.Exists(Env));
        Assert.False(Directory.Exists(State));
        Assert.Equal(new[] { Config }, Directory.GetFiles(Home, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("key")]
    [InlineData("model")]
    [InlineData("url")]
    public void Configure_IndividualChangesWriteOnlyAffectedFileAndKeepMissingOriginals(string change)
    {
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        var writes = new List<string>();
        var tracked = CreateConfigurator(writes.Add);
        var endpoint = change == "url" ? new Uri("https://localhost:9000/v1") : Endpoint;
        var key = change == "key" ? "new-secret" : "secret";
        var model = change == "model" ? "new-model" : "gpt-5";

        tracked.Configure(Home, endpoint, key, model);

        Assert.Equal(new[] { change == "key" ? Env : Config, Path.Combine(State, "state.json") }, writes);
        Assert.True(configurator.Status(Home, endpoint, model));
        Assert.False(File.Exists(Path.Combine(State, "config.original")));
        Assert.False(File.Exists(Path.Combine(State, "env.original")));
        Assert.True(configurator.Uninstall(Home));
        Assert.False(File.Exists(Config));
        Assert.False(File.Exists(Env));
    }

    [Fact]
    public void Configure_MalformedDotenvLeavesConfigAndEnvironmentUntouched()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'");
        File.WriteAllText(Env, "CODEXLB_API_KEY='secret");
        var original = Snapshot();

        var exception = Assert.Throws<InvalidOperationException>(() => configurator.Configure(Home, Endpoint, "secret", "gpt-5"));

        Assert.DoesNotContain("secret", exception.ToString());
        AssertSnapshot(original);
        Assert.False(Directory.Exists(State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfigureAndUninstall_PreferLegacyStateAndPreserveOriginals(bool currentExists)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\r\n", new UTF8Encoding(true));
        File.WriteAllText(Env, "OTHER=original\r\n", new UTF8Encoding(true));
        var originalConfig = File.ReadAllBytes(Config);
        var originalEnv = File.ReadAllBytes(Env);
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        var legacy = Path.Combine(Home, ".opencode-luna-proxy-codex");
        Directory.Move(State, legacy);
        if (currentExists)
        {
            Directory.CreateDirectory(State);
            File.WriteAllText(Path.Combine(State, "state.json"), "untouched");
        }

        Assert.True(configurator.Status(Home, Endpoint, "gpt-5"));
        configurator.Configure(Home, Endpoint, "changed", "next-model");
        Assert.Equal(originalConfig, File.ReadAllBytes(Path.Combine(legacy, "config.original")));
        Assert.Equal(originalEnv, File.ReadAllBytes(Path.Combine(legacy, "env.original")));
        Assert.True(configurator.Uninstall(Home));
        Assert.Equal(originalConfig, File.ReadAllBytes(Config));
        Assert.Equal(originalEnv, File.ReadAllBytes(Env));
        Assert.Empty(Directory.GetFiles(legacy));
        Assert.Equal(currentExists, Directory.Exists(State));
        if (currentExists)
        {
            Assert.Equal("untouched", File.ReadAllText(Path.Combine(State, "state.json")));
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(true, 4)]
    [InlineData(true, 5)]
    public void LegacyState_WriteFailureRestoresFilesAndBackups(bool uninstall, int failure)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\r\n", new UTF8Encoding(true));
        File.WriteAllText(Env, "OTHER=original\r\n", new UTF8Encoding(true));
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        Directory.Move(State, Path.Combine(Home, ".opencode-luna-proxy-codex"));
        var original = Snapshot();
        var writes = 0;
        var failing = CreateConfigurator(_ =>
        {
            if (++writes == failure)
            {
                throw new IOException();
            }
        });

        if (uninstall)
        {
            Assert.False(failing.Uninstall(Home));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => failing.Configure(Home, Endpoint, "changed", "next-model"));
        }

        AssertSnapshot(original);
        Assert.False(Directory.Exists(State));
        Assert.True(configurator.Uninstall(Home));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Configure_RepairsManagedTrueWithRollbackAndUninstallRestoresOriginalTrue(int failure)
    {
        Directory.CreateDirectory(State);
        var original = new CodexConfigEditor().Apply("# original\r\n", Endpoint).Replace("requires_openai_auth = false", "requires_openai_auth = true");
        File.WriteAllText(Config, original, new UTF8Encoding(true));
        File.WriteAllText(Env, "OTHER=keep\r\nCODEXLB_API_KEY=\"secret\"\r\n", new UTF8Encoding(true));
        var originalConfig = File.ReadAllBytes(Config);
        var originalEnv = File.ReadAllBytes(Env);
        var installed = original.Replace("# original", "# installed");
        File.WriteAllText(Config, installed, new UTF8Encoding(true));
        File.WriteAllBytes(Path.Combine(State, "config.original"), originalConfig);
        File.WriteAllBytes(Path.Combine(State, "env.original"), originalEnv);
        File.WriteAllText(Path.Combine(State, "state.json"), System.Text.Json.JsonSerializer.Serialize(new { OriginalConfig = originalConfig, OriginalEnv = originalEnv, InstalledConfig = File.ReadAllBytes(Config), InstalledEnv = originalEnv }));
        var snapshot = Snapshot();
        Assert.False(configurator.Status(Home, Endpoint));
        var writes = 0;
        var repairing = CreateConfigurator(_ =>
        {
            if (++writes == failure)
            {
                throw new IOException();
            }
        });

        if (failure > 0)
        {
            Assert.Throws<InvalidOperationException>(() => repairing.Configure(Home, Endpoint, "secret"));
            AssertSnapshot(snapshot);
        }

        configurator.Configure(Home, Endpoint, "secret");
        Assert.Equal(installed.Replace("requires_openai_auth = true", "requires_openai_auth = false"), File.ReadAllText(Config));
        Assert.True(File.ReadAllBytes(Config).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(originalEnv, File.ReadAllBytes(Env));
        Assert.Equal(originalConfig, File.ReadAllBytes(Path.Combine(State, "config.original")));
        Assert.True(configurator.Status(Home, Endpoint));
        Assert.True(configurator.Uninstall(Home));
        Assert.Equal(originalConfig, File.ReadAllBytes(Config));
        Assert.Equal(originalEnv, File.ReadAllBytes(Env));
    }

    [Fact]
    public void ConfigureStatusRepairAndUninstall_DoNotTouchAuthJson()
    {
        Directory.CreateDirectory(Home);
        var auth = Path.Combine(Home, "auth.json");
        File.WriteAllText(auth, "sentinel: not credentials\r\n", new UTF8Encoding(true));
        var sentinel = File.ReadAllBytes(auth);
        var timestamp = File.GetLastWriteTimeUtc(auth);

        configurator.Configure(Home, Endpoint, "secret");
        Assert.Equal(sentinel, File.ReadAllBytes(auth));
        Assert.True(configurator.Status(Home, Endpoint));
        configurator.Configure(Home, Endpoint, "changed");
        Assert.Equal(sentinel, File.ReadAllBytes(auth));
        Assert.True(configurator.Uninstall(Home));
        Assert.Equal(sentinel, File.ReadAllBytes(auth));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(auth));
    }

    [Fact]
    public void Uninstall_RollbackFailureRetainsRecoveryStateAfterStateDeletion()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\n");
        File.WriteAllText(Env, "CODEXLB_API_KEY='old'\n");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.AppendAllText(Config, "# user comment\n");
        var recovery = Directory.GetFiles(State).ToDictionary(path => path, File.ReadAllBytes);
        var failing = CreateConfigurator(path =>
        {
            if (path == Path.Combine(State, "config.original"))
            {
                File.Delete(Config);
                Directory.CreateDirectory(Config);
                throw new IOException();
            }
        });

        Assert.False(failing.Uninstall(Home));
        Assert.True(Directory.Exists(Config));
        foreach (var entry in recovery)
        {
            Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
        }
    }

    [Fact]
    public void Uninstall_SemanticLiteralsPreserveInlineCommentsAndDecodeSecret()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "# before\r\n", new UTF8Encoding(true));
        File.WriteAllText(Env, "# before\r\n", new UTF8Encoding(true));
        configurator.Configure(Home, Endpoint, "key$\\\"", "gpt-5");
        File.WriteAllText(Config, File.ReadAllText(Config).Replace("model = \"gpt-5\"", "model = 'gpt-5' # keep model comment"), new UTF8Encoding(true));
        File.WriteAllText(Env, "# before\r\nexport CODEXLB_API_KEY = 'key$\\\"' # keep key comment\r\nOTHER=keep", new UTF8Encoding(true));

        Assert.True(configurator.Uninstall(Home));
        Assert.Contains("# keep model comment\r\n", File.ReadAllText(Config));
        Assert.Equal("# before\r\n# keep key comment\r\nOTHER=keep", File.ReadAllText(Env));
        Assert.True(File.ReadAllBytes(Env).AsSpan().StartsWith(Encoding.UTF8.Preamble));
    }

    [Fact]
    public void Uninstall_PreexistingManagedProviderRestoresOnlyChangedFields()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "[model_providers.codex-lb]\nname = 'old'\nrequires_openai_auth = true\ncustom = 'keep'\n");
        configurator.Configure(Home, Endpoint, "secret");
        File.AppendAllText(Config, "# app change\nextra = true\n");

        Assert.True(configurator.Uninstall(Home));
        Assert.Equal("[model_providers.codex-lb]\nname = \"old\"\nrequires_openai_auth = true\ncustom = 'keep'\n# app change\nextra = true\n", File.ReadAllText(Config));
    }

    [Fact]
    public void Uninstall_MissingCurrentFilesAlreadyMatchMissingOriginals()
    {
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.Delete(Config);
        File.Delete(Env);

        Assert.True(configurator.Uninstall(Home));
        Assert.False(File.Exists(Config));
        Assert.False(File.Exists(Env));
        Assert.Empty(Directory.GetFiles(State));
    }

    [Fact]
    public void Uninstall_MissingOriginalFieldsReportConflictsWithoutRecreatingFiles()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, "model='original'\n");
        File.WriteAllText(Env, "CODEXLB_API_KEY='old'\n");
        configurator.Configure(Home, Endpoint, "secret", "gpt-5");
        File.Delete(Config);
        File.Delete(Env);

        Assert.False(configurator.Uninstall(Home));
        Assert.False(File.Exists(Config));
        Assert.False(File.Exists(Env));
        Assert.True(File.Exists(Path.Combine(State, "state.json")));
    }

    private Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(Home, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);

    private void AssertSnapshot(Dictionary<string, byte[]> expected)
    {
        var actual = Snapshot();
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var item in expected)
        {
            Assert.Equal(item.Value, actual[item.Key]);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}
