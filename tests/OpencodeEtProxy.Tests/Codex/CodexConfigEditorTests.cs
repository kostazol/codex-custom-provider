using OpencodeEtProxy.Codex;
using Tomlyn;
using Tomlyn.Model;

namespace OpencodeEtProxy.Tests.Codex;

public sealed class CodexConfigEditorTests
{
    private static readonly Uri Endpoint = new("http://localhost:8080/v1/");
    private readonly CodexConfigEditor editor = new();

    [Theory]
    [InlineData("[model_providers.codex-lb]\r\nbase_url = 'https://saved.example.test'\r\n")]
    [InlineData("model_providers = { codex-lb = { base_url = 'https://saved.example.test' } }\r\n")]
    public void UseOpenAi_RemovesOnlyRootSelectionAndModelOverrides(string provider)
    {
        var source = "\uFEFFmodel_provider = 'codex-lb'\r\nmodel = 'custom'\r\nmodel_reasoning_effort = 'high'\r\nmodel_verbosity = 'low'\r\nunrelated = true\r\n" + provider;

        var selected = editor.UseOpenAi(source);

        Assert.Equal("\uFEFFunrelated = true\r\n" + provider, selected);
        Assert.Equal(selected, editor.UseOpenAi(selected));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void ResetToOpenAi_RemovesNativeOverridesAndEntireOwnedProviderWhilePreservingOtherText(string newline)
    {
        var preserved = "[model_providers.other] # keep" + newline + "base_url = 'https://other.example.test'" + newline + "[projects.'C:\\work']" + newline + "trust_level = 'trusted'";
        var source = "\uFEFFmodel_provider = 'different-custom' # owned" + newline + "model = 'custom-model'" + newline + "model_reasoning_effort = 'high'" + newline + "model_verbosity = 'low'" + newline + "unrelated = true" + newline + "[model_providers.'codex-lb']" + newline + "base_url = 'https://old.example.test'" + newline + "custom_field = 1" + newline + "[model_providers.'codex-lb'.headers]" + newline + "value = 'owned'" + newline + preserved;

        var reset = editor.ResetToOpenAi(source);

        Assert.StartsWith("\uFEFFunrelated = true" + newline, reset);
        Assert.EndsWith(preserved, reset);
        var model = Toml.ToModel(reset.TrimStart('\uFEFF'));
        Assert.False(model.ContainsKey("model_provider"));
        Assert.False(model.ContainsKey("model"));
        Assert.False(((TomlTable)model["model_providers"]).ContainsKey("codex-lb"));
        Assert.Equal(reset, editor.ResetToOpenAi(reset));
    }

    [Theory]
    [InlineData("model_providers.'codex-lb'.base_url = 'https://old.example.test'\n")]
    [InlineData("[model_providers]\ncodex-lb = { base_url = 'https://old.example.test', extra = 1 }\n")]
    public void ResetToOpenAi_RemovesOwnedDottedAndInlineProviderEntries(string source)
    {
        var reset = editor.ResetToOpenAi(source);
        var model = Toml.ToModel(reset);
        Assert.False(model.TryGetValue("model_providers", out var providers) && ((TomlTable)providers).ContainsKey("codex-lb"));
    }

    [Fact]
    public void ResetToOpenAi_PreservesUnrelatedInlineProviderContainer()
    {
        const string preserved = "model_providers = { other = { base_url = 'https://other.example.test' } }\r\n";
        Assert.Equal(preserved, editor.ResetToOpenAi("model_provider = 'other'\r\n" + preserved));
    }

    [Theory]
    [InlineData("")]
    [InlineData("model  = 'native-model' # keep\r\nmodel_reasoning_effort = 'low'\r\n")]
    public void Apply_NoOverrides_PreservesOrOmitsModelAndReasoning(string source)
    {
        var result = editor.Apply(source, Endpoint);
        var model = Toml.ToModel(result);

        Assert.StartsWith(source, result);
        Assert.Equal("codex-lb", model["model_provider"]);
        Assert.Equal(source.Length > 0, model.ContainsKey("model"));
        Assert.Equal(source.Length > 0, model.ContainsKey("model_reasoning_effort"));
        Assert.DoesNotContain("model_catalog_json", result);
        Assert.DoesNotContain("whitelist", result);
        Assert.Equal(result, editor.Apply(result, Endpoint));
        editor.Validate(result, Endpoint);
    }

    [Fact]
    public void Apply_ReasoningOnly_DoesNotSetModel()
    {
        var result = editor.Apply(string.Empty, Endpoint, reasoningEffort: "high");
        var model = Toml.ToModel(result);

        Assert.False(model.ContainsKey("model"));
        Assert.Equal("high", model["model_reasoning_effort"]);
        editor.Validate(result, Endpoint, reasoningEffort: "high");
    }

    [Fact]
    public void Apply_NewDocumentSetsAllSettingsAndIsIdempotent()
    {
        var result = editor.Apply(string.Empty, Endpoint, "gpt-5", "high");
        var model = Toml.ToModel(result);
        var providers = Assert.IsType<TomlTable>(model["model_providers"]);
        var provider = Assert.IsType<TomlTable>(providers["codex-lb"]);

        Assert.Equal("codex-lb", model["model_provider"]);
        Assert.Equal("gpt-5", model["model"]);
        Assert.Equal("high", model["model_reasoning_effort"]);
        Assert.Equal("openai", provider["name"]);
        Assert.Equal("http://localhost:8080/v1", provider["base_url"]);
        Assert.Equal("http://localhost:8080/v1/models", provider["model_catalog_url"]);
        Assert.Equal("responses", provider["wire_api"]);
        Assert.Equal("CODEXLB_API_KEY", provider["env_key"]);
        Assert.Equal(true, provider["supports_websockets"]);
        Assert.Equal(false, provider["requires_openai_auth"]);
        Assert.Equal(result, editor.Apply(result, Endpoint, "gpt-5", "high"));
        editor.Validate(result, Endpoint, "gpt-5", "high");
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Apply_PreservesUnrelatedTextAndOnlyReplacesValueSpans(string newline)
    {
        var source = string.Join(newline, "# top", "model  = 'old' # model", "model_provider='other'", "notes = '''", "[model_providers.codex-lb]", "name = 'not a setting'", "'''", "[model_providers.other] # other", "name='keep'", "[ 'model_providers' . \"codex-lb\" ] # owned", "name  = 'old' # name", "base_url = '''old", "multiline''' # url", "wire_api='chat'", "env_key='OLD'", "supports_websockets=false # socket", "requires_openai_auth=false", "custom = { a = 1 }", "[profiles.work]", "model = 'keep'", "");
        var expected = source.Replace("model  = 'old'", "model  = \"gpt-5\"").Replace("model_provider='other'", "model_provider=\"codex-lb\"").Replace("name  = 'old'", "name  = \"openai\"").Replace("'''old" + newline + "multiline'''", "\"http://localhost:8080/v1\"").Replace("wire_api='chat'", "wire_api=\"responses\"").Replace("env_key='OLD'", "env_key=\"CODEXLB_API_KEY\"").Replace("supports_websockets=false", "supports_websockets=true");

        var result = editor.Apply(source, Endpoint, "gpt-5");

        expected = expected.Replace("[profiles.work]", "model_catalog_url = \"http://localhost:8080/v1/models\"" + newline + "[profiles.work]");
        Assert.Equal(expected, result);
        editor.Validate(result, Endpoint, "gpt-5");
    }

    [Theory]
    [InlineData("model_providers.codex-lb.name = 'old'\n")]
    [InlineData("[model_providers]\n'codex-lb'.name = 'old'\n")]
    [InlineData("[\"model_providers\".'codex-lb']\nname = 'old'\n")]
    [InlineData("[model_providers.codex-lb.extra]\nkeep = 1\n")]
    [InlineData("[model_providers.other]\nname = 'keep'\n")]
    [InlineData("[model_providers]\n")]
    [InlineData("\"model_providers.codex-lb\" = 'unrelated'\n")]
    public void Apply_SupportsQuotedAndDottedTablesAndKeys(string source)
    {
        var result = editor.Apply(source, Endpoint, "gpt-5");

        editor.Validate(result, Endpoint, "gpt-5");
        Assert.Equal(result, editor.Apply(result, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Apply_DoesNotActivateOrChangeReasoningWhenDisabled()
    {
        const string source = "model='keep'\nmodel_provider='other'\nmodel_reasoning_effort='low'\n";

        var result = editor.Apply(source, Endpoint, "gpt-5", "high", false);

        Assert.StartsWith(source, result);
        editor.Validate(result, Endpoint, "different", "different", false);
        Assert.Throws<FormatException>(() => editor.Validate(result, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Apply_NullReasoningPreservesExistingValue()
    {
        var result = editor.Apply("model_reasoning_effort='low'\n", Endpoint, "gpt-5");

        Assert.StartsWith("model_reasoning_effort='low'\n", result);
        editor.Validate(result, Endpoint, "gpt-5");
    }

    [Theory]
    [InlineData("model = \"unterminated")]
    [InlineData("model = 'a'\nmodel = 'b'\n")]
    [InlineData("[model_providers.codex-lb]\n[model_providers.codex-lb]\n")]
    [InlineData("model_providers = { other = { name = 'keep' } }\n")]
    [InlineData("[model_providers]\ncodex-lb = { name = 'old' }\n")]
    [InlineData("[[model_providers.codex-lb]]\nname='old'\n")]
    [InlineData("[[model_providers]]\nname='old'\n")]
    [InlineData("[model_providers.codex-lb.name]\nvalue='old'\n")]
    [InlineData("model.part = 'old'\n")]
    [InlineData("model = ['old']\n")]
    [InlineData("[model_providers.codex-lb]\nname = { value = 'old' }\n")]
    public void Apply_RejectsMalformedOrUnsupportedOwnedConstructs(string source)
    {
        Assert.Throws<FormatException>(() => editor.Apply(source, Endpoint, "gpt-5"));
        Assert.Throws<FormatException>(() => editor.Validate(source, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Apply_PreservesUnrelatedArraysInlineTablesUnicodeAndMultilineStrings()
    {
        const string source = "title='😀'\nmetadata={ text='keep' }\n[[unrelated]]\nx='one'\n[[unrelated]]\nx='two'\ntext=\"\"\"\nmodel='fake'\n[model_providers.codex-lb]\n\"\"\"\n";

        var result = editor.Apply(source, Endpoint, "quoted\"\\\n😀");

        Assert.Contains(source[..source.IndexOf("[[", StringComparison.Ordinal)], result);
        Assert.Contains(source[source.IndexOf("[[", StringComparison.Ordinal)..], result);
        editor.Validate(result, Endpoint, "quoted\"\\\n😀");
    }

    [Theory]
    [InlineData("# keep", false)]
    [InlineData("# keep\r\n", true)]
    [InlineData("\uFEFF# keep", false)]
    [InlineData("\uFEFF# keep\r\n", true)]
    public void Apply_PreservesBomAndFinalNewline(string source, bool finalNewline)
    {
        var result = editor.Apply(source, Endpoint, "gpt-5");

        Assert.Equal(source.StartsWith('\uFEFF'), result.StartsWith('\uFEFF'));
        Assert.Equal(finalNewline, result.EndsWith('\n'));
        Assert.StartsWith(source, result);
        Assert.Equal(result, editor.Apply(result, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Validate_AcceptsEquivalentLiteralFormattingWithoutRewriting()
    {
        var source = editor.Apply(string.Empty, Endpoint, "gpt-5").Replace("\"openai\"", "'openai'");

        editor.Validate(source, Endpoint, "gpt-5");
        Assert.Equal(source, editor.Apply(source, Endpoint, "gpt-5"));
        Assert.Throws<FormatException>(() => editor.Validate(source, new Uri("http://localhost:9000"), "gpt-5"));
        Assert.Throws<FormatException>(() => editor.Validate(source, Endpoint, "other"));
        Assert.Throws<FormatException>(() => editor.Validate(source, Endpoint, "gpt-5", "high"));
        Assert.Throws<FormatException>(() => editor.Validate(string.Empty, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Validate_RejectsOldAuthFlagAndApplyRepairsOnlyThatValue()
    {
        var expected = editor.Apply("# keep\r\n", Endpoint);
        var source = expected.Replace("requires_openai_auth = false", "requires_openai_auth = true");

        Assert.Throws<FormatException>(() => editor.Validate(source, Endpoint));
        Assert.Equal(expected, editor.Apply(source, Endpoint));
        editor.Validate(expected, Endpoint);
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("file:///tmp/test")]
    public void Apply_RejectsInvalidEndpoints(string endpoint)
    {
        Assert.Throws<ArgumentException>(() => editor.Apply(string.Empty, new Uri(endpoint, UriKind.RelativeOrAbsolute), "gpt-5"));
    }

    [Fact]
    public void Apply_PreservesIndentedTableHeadersAndUnicodeBeforeEditedSpans()
    {
        const string source = "title = '😀'\nmodel = 'old' # keep\n  [model_providers.codex-lb] # header\nname='old'\n  [other] # next\nkeep='unchanged'";

        var result = editor.Apply(source, Endpoint, "gpt-5");

        Assert.Contains("title = '😀'\nmodel = \"gpt-5\" # keep\n", result);
        Assert.Contains("  [model_providers.codex-lb] # header\n", result);
        Assert.EndsWith("  [other] # next\nkeep='unchanged'", result);
        editor.Validate(result, Endpoint, "gpt-5");
    }

    [Fact]
    public void Apply_DoesNotConfuseQuotedDotsOrEscapedTableNames()
    {
        const string source = "[model_providers.\"codex.lb\"]\nname='keep'\n[\"model_providers\".\"codex\\u002Dlb\"]\n\"na\\u006De\"='old'\n";

        var result = editor.Apply(source, Endpoint, "gpt-5");

        Assert.Contains("[model_providers.\"codex.lb\"]\nname='keep'\n", result);
        Assert.Contains("\"na\\u006De\"=\"openai\"", result);
        editor.Validate(result, Endpoint, "gpt-5");
        Assert.Equal(result, editor.Apply(result, Endpoint, "gpt-5"));
    }

    [Fact]
    public void Apply_UpdatesReasoningAndPreservesUnownedProviderSettings()
    {
        const string source = "model_reasoning_effort='low' # effort\n[model_providers.codex-lb]\nhttp_headers={ X='keep' }\n";

        var result = editor.Apply(source, Endpoint, "gpt-5", "high");

        Assert.Contains("model_reasoning_effort=\"high\" # effort", result);
        Assert.Contains("http_headers={ X='keep' }\n", result);
        editor.Validate(result, Endpoint, "gpt-5", "high");
    }

    [Fact]
    public void Apply_HttpsKeepsAutomaticDiscoveryByDefaultAndRetargetsAnExplicitCatalog()
    {
        var endpoint = new Uri("https://gateway.example.test/team/backend-api/codex");
        var initial = editor.Apply(string.Empty, endpoint);
        Assert.DoesNotContain("model_catalog_url", initial);

        var old = editor.Apply("# keep\r\n", Endpoint);
        var updated = editor.Apply(old, endpoint);
        Assert.StartsWith("# keep\r\n", updated);
        Assert.Contains("model_catalog_url = \"https://gateway.example.test/team/backend-api/codex/models\"", updated);
        Assert.DoesNotContain("localhost:8080", updated);
        editor.Validate(updated, endpoint);
        Assert.Equal(updated, editor.Apply(updated, endpoint));
    }

    [Fact]
    public void Restore_LoopbackInstallationRestoresPreviousCatalogOverride()
    {
        const string original = "[model_providers.codex-lb]\nmodel_catalog_url = 'http://localhost:8080/catalog'\n";
        var installed = editor.Apply(original, Endpoint);
        var current = "extra = true\n" + installed;
        var conflicts = new List<string>();
        var restored = editor.Restore(original, installed, current, conflicts);

        Assert.Empty(conflicts);
        Assert.Contains("extra = true\n", restored);
        Assert.Contains("http://localhost:8080/catalog", restored);
        Assert.DoesNotContain("http://localhost:8080/v1/models", restored);
    }
}
