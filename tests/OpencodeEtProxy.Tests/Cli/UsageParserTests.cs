using OpencodeEtProxy.Cli;

namespace OpencodeEtProxy.Tests.Cli;

public sealed class UsageParserTests
{
    [Fact]
    public void Parse_UsageDefaultsToText()
    {
        var options = CommandLineParser.Parse(["usage"]);
        Assert.Equal(InstallerCommand.Usage, options.Command);
        Assert.False(options.Json);
        Assert.False(options.Summary);
        Assert.False(options.NoPrompt);
    }

    [Theory]
    [InlineData("--url")]
    [InlineData("--base-url")]
    public void Parse_UsageJsonSelectsProviderAndHome(string urlOption)
    {
        var options = CommandLineParser.Parse(["usage", "--json", "--no-prompt", urlOption, "https://example.test/team/backend-api/codex", "--client", "codex", "--codex-home", "custom-codex"]);
        Assert.Equal(InstallerCommand.Usage, options.Command);
        Assert.True(options.Json);
        Assert.True(options.NoPrompt);
        Assert.Equal("https://example.test/team/v1/", options.BaseUri?.AbsoluteUri);
        Assert.Equal("custom-codex", options.CodexHome);
    }

    [Fact]
    public void Parse_UsageSummaryPreservesNoPrompt()
    {
        var options = CommandLineParser.Parse(["usage", "--summary", "--no-prompt"]);
        Assert.True(options.Summary);
        Assert.True(options.NoPrompt);
        Assert.False(options.Json);
        Assert.Throws<ArgumentException>(() => CommandLineParser.Parse(["usage", "--summary", "--json"]));
    }

    [Theory]
    [InlineData("install")]
    [InlineData("repair")]
    [InlineData("uninstall")]
    [InlineData("status")]
    [InlineData("doctor")]
    public void Parse_UsageFormattingFlagsAreLimitedToUsage(string command)
    {
        foreach (var option in new[] { "--json", "--summary", "--no-prompt" })
        {
            Assert.Throws<ArgumentException>(() => CommandLineParser.Parse([command, option]));
        }
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--summary")]
    [InlineData("--no-prompt")]
    public void Parse_FormattingFlagWithoutUsageCommandIsRejected(string option)
    {
        Assert.Throws<ArgumentException>(() => CommandLineParser.Parse([option]));
    }

    [Fact]
    public void Parse_UsageHelpDoesNotEnforceFormattingRestrictions()
    {
        Assert.Equal(InstallerCommand.Help, CommandLineParser.Parse(["usage", "--json", "--summary", "--no-prompt", "--help"]).Command);
        Assert.Contains("usage", CommandLineParser.HelpText);
        Assert.Contains("--json", CommandLineParser.HelpText);
        Assert.Contains("--no-prompt", CommandLineParser.HelpText);
    }
}
