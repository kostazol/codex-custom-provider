using OpencodeEtProxy.Cli;

namespace OpencodeEtProxy.Tests.Cli;

public sealed class CommandLineParserTests
{
    [Fact]
    public void Parse_DefaultsToDesktopInstallWithoutPreferenceOverrides()
    {
        var result = CommandLineParser.Parse([]);
        Assert.Equal(InstallerCommand.Install, result.Command);
        Assert.Null(result.BaseUri);
        Assert.Null(result.Model);
        Assert.Null(result.ReasoningEffort);
        Assert.Null(result.CodexHome);
        Assert.False(result.NoActivate);
    }

    [Fact]
    public void Parse_ExplicitAddressOverridesThePreset()
    {
        Assert.Equal("https://provider.example/v1/", CommandLineParser.Parse([], "https://provider.example").BaseUri?.AbsoluteUri);
        Assert.Equal("https://example.test/v1/", CommandLineParser.Parse(["--url", "https://example.test"], "https://provider.example").BaseUri?.AbsoluteUri);
    }

    [Fact]
    public void Parse_CodexClientAliasRetainsDefaultBehavior()
    {
        Assert.Equal(CommandLineParser.Parse([]), CommandLineParser.Parse(["--client", "codex"]));
    }

    [Theory]
    [InlineData("opencode")]
    [InlineData("both")]
    [InlineData("PRIVATE_CLIENT")]
    public void Parse_UnsupportedClientsAreRejectedWithoutEchoingInput(string client)
    {
        var error = Assert.Throws<ArgumentException>(() => CommandLineParser.Parse(["--client", client]));
        Assert.DoesNotContain(client, error.Message);
    }

    [Theory]
    [InlineData("install", InstallerCommand.Install)]
    [InlineData("repair", InstallerCommand.Repair)]
    [InlineData("uninstall", InstallerCommand.Uninstall)]
    [InlineData("doctor", InstallerCommand.Doctor)]
    [InlineData("status", InstallerCommand.Status)]
    [InlineData("usage", InstallerCommand.Usage)]
    [InlineData("help", InstallerCommand.Help)]
    public void Parse_KnownCommandIsRetained(string command, InstallerCommand expected)
    {
        Assert.Equal(expected, CommandLineParser.Parse([command]).Command);
    }

    [Fact]
    public void Parse_ExplicitPreferencesAndHomeAreRetained()
    {
        var result = CommandLineParser.Parse(["install", "--url", "https://example.test/team/backend-api/codex", "--model", "custom-native-model", "--reasoning-effort", "high", "--codex-home", "C:\\Desktop Home", "--no-activate"]);
        Assert.Equal("https://example.test/team/v1/", result.BaseUri?.AbsoluteUri);
        Assert.Equal("custom-native-model", result.Model);
        Assert.Equal("high", result.ReasoningEffort);
        Assert.Equal("C:\\Desktop Home", result.CodexHome);
        Assert.True(result.NoActivate);
    }

    [Theory]
    [InlineData("--config")]
    [InlineData("--skip-smoke-test")]
    [InlineData("--test-inference")]
    public void Parse_RemovedOptionsAreRejected(string option)
    {
        Assert.Throws<ArgumentException>(() => CommandLineParser.Parse([option]));
        Assert.DoesNotContain(option, CommandLineParser.HelpText);
    }

    [Theory]
    [InlineData("--url")]
    [InlineData("--base-url")]
    [InlineData("--client")]
    [InlineData("--model")]
    [InlineData("--reasoning-effort")]
    [InlineData("--codex-home")]
    public void Parse_MissingOptionValueIsRejected(string option)
    {
        Assert.Throws<ArgumentException>(() => CommandLineParser.Parse([option]));
        Assert.Throws<ArgumentException>(() => CommandLineParser.Parse([option, "--help"]));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("minimal")]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("xhigh")]
    public void Parse_SupportedReasoningEffortIsRetained(string effort)
    {
        Assert.Equal(effort, CommandLineParser.Parse(["--reasoning-effort", effort]).ReasoningEffort);
    }

    [Theory]
    [InlineData("--model", "PRIVATE MODEL")]
    [InlineData("--model", "PRIVATE\nMODEL")]
    [InlineData("--reasoning-effort", "PRIVATE_EFFORT")]
    public void Parse_InvalidPreferencesDoNotEchoInput(string option, string value)
    {
        var error = Assert.Throws<ArgumentException>(() => CommandLineParser.Parse([option, value]));
        Assert.DoesNotContain(value, error.Message);
    }

    [Theory]
    [InlineData("https://example.test", "https://example.test/v1/")]
    [InlineData("https://example.test/team/v1", "https://example.test/team/v1/")]
    [InlineData("https://example.test/team/backend-api/codex", "https://example.test/team/v1/")]
    public void Parse_NormalizesProviderRoutes(string address, string expected)
    {
        Assert.Equal(expected, CommandLineParser.Parse(["--url", address]).BaseUri?.AbsoluteUri);
    }

    [Fact]
    public void Parse_UnknownCommandDoesNotEchoInput()
    {
        var error = Assert.Throws<ArgumentException>(() => CommandLineParser.Parse(["PRIVATE_COMMAND"]));
        Assert.DoesNotContain("PRIVATE_COMMAND", error.Message);
        Assert.DoesNotContain("OpenCode", CommandLineParser.HelpText);
    }
}
