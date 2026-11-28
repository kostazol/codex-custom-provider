using OpencodeEtProxy.Codex;
using Tomlyn;
using Tomlyn.Model;

namespace OpencodeEtProxy.Tests.Codex;

public sealed class ProviderActivationTests
{
    [Theory]
    [InlineData("", "\n")]
    [InlineData("model_provider = \"openai\" # retained comment\n", "\n")]
    [InlineData("\"model_provider\" = \"openai\" # retained comment\n", "\r\n")]
    [InlineData("\uFEFF", "\r\n")]
    public void ActivateProvider_PreservesExistingDefinitionFormattingAndUnrelatedSettings(string prefix, string newline)
    {
        var source = (prefix + "# retained settings\nunrelated = true\n\n[model_providers.codex-lb]\nbase_url = \"https://provider.example.test/backend-api/codex\"\ncustom_option = 'retained'\n\n[mcp_servers.other]\ncommand = 'retained'\n").Replace("\n", newline);
        var editor = new CodexConfigEditor();
        var activated = editor.ActivateProvider(source);
        var values = Toml.ToModel(activated.TrimStart('\uFEFF'));
        Assert.Equal("codex-lb", values["model_provider"]);
        Assert.True((bool)values["unrelated"]);
        var other = (TomlTable)((TomlTable)values["mcp_servers"])["other"];
        Assert.Equal("retained", other["command"]);
        Assert.Contains(source[source.IndexOf("# retained settings", StringComparison.Ordinal)..], activated);
        Assert.Equal(activated, editor.ActivateProvider(activated));
        Assert.Equal(source.StartsWith('\uFEFF'), activated.StartsWith('\uFEFF'));
    }

    [Fact]
    public void ActivateProvider_RejectsMissingDefinitionWithoutWritingConfiguration()
    {
        Assert.Throws<FormatException>(() => new CodexConfigEditor().ActivateProvider("model_provider = \"openai\"\n"));
    }
}
