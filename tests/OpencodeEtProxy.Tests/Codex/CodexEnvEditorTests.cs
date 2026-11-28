using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy.Tests.Codex;

public sealed class CodexEnvEditorTests
{
    private readonly CodexEnvEditor editor = new();

    [Fact]
    public void RemoveApiKey_RemovesAllOwnedAssignmentsAndPreservesOtherValuesBomAndComments()
    {
        var source = "\uFEFF# keep\r\nOTHER_KEY='unchanged'\r\nexport CODEXLB_API_KEY=\"first\" # key comment\r\nCODEXLB_API_KEY=$EXTERNAL\r\nLAST=plain";

        var removed = editor.RemoveApiKey(source);

        Assert.Equal("\uFEFF# keep\r\nOTHER_KEY='unchanged'\r\n# key comment\r\nLAST=plain", removed);
        Assert.Null(editor.GetApiKey(removed));
        Assert.Equal(removed, editor.RemoveApiKey(removed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain")]
    [InlineData("dollar$HOME${SECRET}")]
    [InlineData("quotes\"'backslash\\end\\")]
    [InlineData(" spaces # hash = equals\ttab")]
    [InlineData("ключ😀")]
    public void Apply_RoundTripsEscapesAndIsIdempotent(string apiKey)
    {
        var result = editor.Apply(string.Empty, apiKey);

        Assert.StartsWith("CODEXLB_API_KEY=\"", result);
        Assert.Equal(apiKey, editor.GetApiKey(result));
        Assert.Equal(result, editor.Apply(result, apiKey));
        if (apiKey.Contains('$'))
        {
            Assert.Contains("\\$", result);
        }
    }

    [Fact]
    public void Apply_PreservesUnrelatedLinesWhitespaceAndComments()
    {
        const string source = "# header\r\nOTHER = 'keep' # same\r\n  export CODEXLB_API_KEY = 'old'  # key\r\nCODEX_API_KEY=leave\r\nCODEXLB_API_KEY_SUFFIX=leave\r\n";

        var result = editor.Apply(source, "new");

        Assert.Equal(source.Replace("'old'", "\"new\""), result);
        Assert.Equal("new", editor.GetApiKey(result));
    }

    [Fact]
    public void Apply_CollapsesDuplicatesAndPreservesComments()
    {
        const string source = "CODEXLB_API_KEY=one # first\nOTHER=keep\nexport CODEXLB_API_KEY='two' # second\nCODEXLB_API_KEY=three\n# end\n";

        Assert.Equal("three", editor.GetApiKey(source));
        var result = editor.Apply(source, "new");

        Assert.Equal("CODEXLB_API_KEY=\"new\" # first\nOTHER=keep\n# second\n# end\n", result);
        Assert.Equal(result, editor.Apply(result, "new"));
    }

    [Theory]
    [InlineData("CODEXLB_API_KEY=plain # comment", "plain")]
    [InlineData("CODEXLB_API_KEY=has#hash", "has#hash")]
    [InlineData("export CODEXLB_API_KEY = 'literal$HOME\\path'", "literal$HOME\\path")]
    [InlineData("CODEXLB_API_KEY=\"a\\\"b\\\\c\\$d\" # comment", "a\"b\\c$d")]
    [InlineData("CODEXLB_API_KEY=", "")]
    [InlineData("CODEXLB_API_KEY= # empty", "")]
    [InlineData("CODEXLB_API_KEY=abc\\$def", "abc$def")]
    [InlineData("CODEXLB_API_KEY=my\\ cool\\ value", "my cool value")]
    [InlineData("CODEXLB_API_KEY='it'\\''s'", "it's")]
    public void GetApiKey_ReadsSupportedForms(string source, string expected)
    {
        Assert.Equal(expected, editor.GetApiKey(source));
    }

    [Theory]
    [InlineData("CODEXLB_API_KEY")]
    [InlineData("CODEXLB_API_KEY: value")]
    [InlineData("CODEXLB_API_KEY='unclosed")]
    [InlineData("CODEXLB_API_KEY=\"value\" trailing")]
    [InlineData("CODEXLB_API_KEY='line\nline'")]
    [InlineData("CODEXLB_API_KEY=\"line\\nline\"")]
    [InlineData("CODEXLB_API_KEY=\"unknown\\q\"")]
    [InlineData("CODEXLB_API_KEY=\"tab\\t\"")]
    [InlineData("CODEXLB_API_KEY=abc\\")]
    [InlineData("CODEXLB_API_KEY=\"new\"# comment")]
    public void Editors_RejectMalformedOwnedAssignments(string source)
    {
        Assert.Throws<FormatException>(() => editor.Apply(source, "new"));
        Assert.Throws<FormatException>(() => editor.GetApiKey(source));
    }

    [Theory]
    [InlineData("line\nline")]
    [InlineData("line\rline")]
    [InlineData("line\0line")]
    public void Apply_RejectsInvalidKeys(string key)
    {
        Assert.Throws<ArgumentException>(() => editor.Apply(string.Empty, key));
    }

    [Theory]
    [InlineData("# keep", false)]
    [InlineData("# keep\r\n", true)]
    [InlineData("\uFEFF# keep", false)]
    [InlineData("\uFEFF# keep\r\n", true)]
    public void Apply_PreservesBomLineEndingsAndFinalNewline(string source, bool finalNewline)
    {
        var result = editor.Apply(source, "new");

        Assert.StartsWith(source, result);
        Assert.Equal(finalNewline, result.EndsWith('\n'));
        Assert.Equal("new", editor.GetApiKey(result));
        Assert.Equal(result, editor.Apply(result, "new"));
        if (source.Contains("\r\n", StringComparison.Ordinal))
        {
            Assert.DoesNotContain("\n", result.Replace("\r\n", string.Empty));
        }
    }

    [Fact]
    public void Apply_DoesNotTreatMultilineUnrelatedStringContentsAsAssignments()
    {
        const string source = "OTHER=\"multiline\nCODEXLB_API_KEY=fake\nlast\" # keep\n# CODEXLB_API_KEY=comment\nCODEX_API_KEY=old\n";

        Assert.Null(editor.GetApiKey(source));
        var result = editor.Apply(source, "new");

        Assert.StartsWith(source, result);
        Assert.Equal("new", editor.GetApiKey(result));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Apply_PreservesMissingFinalNewlineWhenRemovingLastDuplicate(string newline)
    {
        var source = "\uFEFFCODEXLB_API_KEY=first" + newline + "CODEXLB_API_KEY=last";

        var result = editor.Apply(source, "new");

        Assert.Equal("\uFEFFCODEXLB_API_KEY=\"new\"", result);
        Assert.Equal("new", editor.GetApiKey(result));
        Assert.Equal(result, editor.Apply(result, "new"));
    }

    [Theory]
    [InlineData("CODEXLB_API_KEY=\r\n", "CODEXLB_API_KEY=\"new\"\r\n")]
    [InlineData("CODEXLB_API_KEY= # comment\n", "CODEXLB_API_KEY= \"new\" # comment\n")]
    [InlineData("\uFEFFCODEXLB_API_KEY='old'", "\uFEFFCODEXLB_API_KEY=\"new\"")]
    public void Apply_HandlesEmptyValuesCommentsAndBom(string source, string expected)
    {
        var result = editor.Apply(source, "new");

        Assert.Equal(expected, result);
        Assert.Equal("new", editor.GetApiKey(result));
        Assert.Equal(result, editor.Apply(result, "new"));
    }

    [Theory]
    [InlineData("${TOKEN}")]
    [InlineData("$TOKEN")]
    [InlineData("\"${TOKEN}\"")]
    [InlineData("prefix\"$TOKEN\"suffix")]
    [InlineData("'literal'$TOKEN")]
    public void GetApiKey_RejectsInterpolationWithoutLeakingSource(string value)
    {
        var source = "TOKEN=private-secret\nCODEXLB_API_KEY=" + value;

        var exception = Assert.Throws<FormatException>(() => editor.GetApiKey(source));

        Assert.Equal("Unsupported dotenv interpolation.", exception.Message);
        Assert.Null(exception.InnerException);
        Assert.DoesNotContain("private-secret", exception.ToString());
        Assert.DoesNotContain(value, exception.ToString());
    }

    [Theory]
    [InlineData("OTHER.VALUE=\"first\nCODEXLB_API_KEY=fake\nlast\" # keep\n")]
    [InlineData("export OTHER.VALUE='first\nCODEXLB_API_KEY=fake\nlast'\n")]
    [InlineData("OTHER.VALUE=prefix\"first\nCODEXLB_API_KEY=fake\nlast\"suffix\n")]
    [InlineData("OTHER.VALUE=\"one\"'first\nCODEXLB_API_KEY=fake\nlast'\n")]
    [InlineData("CODEXLB_API_KEY.SUFFIX=\"first\nCODEXLB_API_KEY=fake\nlast\"\n")]
    public void Apply_PreservesCompleteDottedAndMixedQuotedRecords(string source)
    {
        Assert.Null(editor.GetApiKey(source));

        var result = editor.Apply(source, "new");

        Assert.Equal(source + "CODEXLB_API_KEY=\"new\"\n", result);
        Assert.Equal("new", editor.GetApiKey(result));
        Assert.Equal(result, editor.Apply(result, "new"));
    }

    [Theory]
    [InlineData("\\${TOKEN}", "${TOKEN}")]
    [InlineData("\"abc\\$def\"", "abc$def")]
    [InlineData("'${TOKEN}'", "${TOKEN}")]
    [InlineData("abc\\\\def", "abc\\def")]
    [InlineData("'a'\"b\"c", "abc")]
    public void GetApiKey_DecodesLiteralValuesWithoutExpansion(string value, string expected)
    {
        Assert.Equal(expected, editor.GetApiKey("CODEXLB_API_KEY=" + value));
    }

    [Fact]
    public void Apply_EmitsLiteralTabInsteadOfUnsupportedEscape()
    {
        var result = editor.Apply(string.Empty, "a\tb");

        Assert.Equal("CODEXLB_API_KEY=\"a\tb\"\n", result);
        Assert.Equal("a\tb", editor.GetApiKey(result));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Editors_RespectInjectedPlatformNameComparison(bool ignoreCase)
    {
        var platformEditor = new CodexEnvEditor(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        const string source = "codexlb_api_key=lower # keep\nCODEXLB_API_KEY=upper\nCodexlb_Api_Key=last\n";

        Assert.Equal(ignoreCase ? "last" : "upper", platformEditor.GetApiKey(source));
        var result = platformEditor.Apply(source, "new");

        Assert.Equal(ignoreCase ? "codexlb_api_key=\"new\" # keep\n" : "codexlb_api_key=lower # keep\nCODEXLB_API_KEY=\"new\"\nCodexlb_Api_Key=last\n", result);
        Assert.Equal("new", platformEditor.GetApiKey(result));
        Assert.Equal(result, platformEditor.Apply(result, "new"));
    }

    [Fact]
    public void Editors_DefaultComparisonMatchesOperatingSystem()
    {
        const string source = "codexlb_api_key=lower\n";

        Assert.Equal(OperatingSystem.IsWindows() ? "lower" : null, editor.GetApiKey(source));
        Assert.Equal(OperatingSystem.IsWindows() ? "codexlb_api_key=\"new\"\n" : source + "CODEXLB_API_KEY=\"new\"\n", editor.Apply(source, "new"));
    }

    [Fact]
    public void GetApiKey_RejectsCaseVariantInterpolationOnWindows()
    {
        var windowsEditor = new CodexEnvEditor(StringComparer.OrdinalIgnoreCase);

        Assert.Throws<FormatException>(() => windowsEditor.GetApiKey("codexlb_api_key=${TOKEN}"));
        Assert.Throws<FormatException>(() => windowsEditor.GetApiKey("codexlb_api_key=\"secret\\q\""));
        Assert.Throws<FormatException>(() => windowsEditor.Apply("codexlb_api_key: secret", "new"));
    }

    [Fact]
    public void Apply_CanReplaceInterpolationAfterCallerSuppliesNewCredential()
    {
        const string source = "TOKEN=private-secret\r\nCODEXLB_API_KEY=\"${TOKEN}\" # keep\r\n";

        var result = editor.Apply(source, "explicit-key");

        Assert.Equal("TOKEN=private-secret\r\nCODEXLB_API_KEY=\"explicit-key\" # keep\r\n", result);
        Assert.Equal("explicit-key", editor.GetApiKey(result));
    }

    [Fact]
    public void Apply_PreservesDottedMultilineRecordWithBomAndCrLf()
    {
        const string source = "\uFEFFOTHER.VALUE=\"first\r\nCODEXLB_API_KEY=fake\r\nlast\" # keep\r\nCODEXLB_API_KEY= # credential";

        var result = editor.Apply(source, "new");

        Assert.Equal(source.Replace("= # credential", "= \"new\" # credential"), result);
        Assert.Equal("new", editor.GetApiKey(result));
        Assert.Equal(result, editor.Apply(result, "new"));
    }

    [Theory]
    [InlineData("OTHER.VALUE=\"unterminated\nCODEXLB_API_KEY=secret")]
    [InlineData("OTHER.VALUE=prefix'first\nCODEXLB_API_KEY=secret")]
    [InlineData("CODEXLB_API_KEY=secret\0value")]
    public void Editors_RejectUnsafeRecordsWithSecretFreeErrors(string source)
    {
        var readError = Assert.Throws<FormatException>(() => editor.GetApiKey(source));
        var writeError = Assert.Throws<FormatException>(() => editor.Apply(source, "new"));

        Assert.DoesNotContain("secret", readError.ToString());
        Assert.DoesNotContain("secret", writeError.ToString());
    }
}
