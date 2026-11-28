using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy.Tests.Codex;

public sealed class CodexProcessCheckerTests
{
    [Theory]
    [InlineData("Codex", true)]
    [InlineData("codex.exe", true)]
    [InlineData("CODEX.EXE", true)]
    [InlineData("codex-app-server", true)]
    [InlineData("codex-app-server.exe", true)]
    [InlineData("ChatGPT", true)]
    [InlineData("ChatGPT.exe", true)]
    [InlineData("chatgpt.exe", true)]
    [InlineData("CHATGPT.EXE", true)]
    [InlineData("codex", false)]
    [InlineData("Codex", false)]
    [InlineData("codex-app-server", false)]
    [InlineData("Codex Helper", false)]
    [InlineData("Codex Helper (Renderer)", false)]
    public void KnownNames_Block(string name, bool windows)
    {
        var checker = new CodexProcessChecker(() => [new(name, true)], windows);
        var error = Assert.Throws<CodexProcessException>(checker.EnsureStopped);
        Assert.True(error.Running);
        Assert.Equal("Закройте Codex и повторите запуск.", error.Message);
    }

    [Theory]
    [InlineData("OpencodeEtProxy")]
    [InlineData("OpencodeEtProxy.exe")]
    [InlineData("CodexSetup.exe")]
    [InlineData("codex-installer")]
    [InlineData("my-codex")]
    [InlineData("codex-app-server-test-notify-capture")]
    [InlineData("node")]
    [InlineData("electron")]
    [InlineData("codex.exe.bak")]
    [InlineData("ChatGPTSetup.exe")]
    [InlineData("ChatGPT-installer")]
    [InlineData("my-ChatGPT.exe")]
    [InlineData("ChatGPTDesktop")]
    [InlineData("ChatGPT.exe.bak")]
    public void UnrelatedNames_DoNotBlock(string name)
    {
        new CodexProcessChecker(() => [new(name, true)], true).EnsureStopped();
        new CodexProcessChecker(() => [new(name, true)], false).EnsureStopped();
    }

    [Theory]
    [InlineData("ChatGPT")]
    [InlineData("ChatGPT.exe")]
    [InlineData("chatgpt.exe")]
    [InlineData("CHATGPT.EXE")]
    public void ChatGptName_OnlyBlocksOnWindows(string name)
    {
        new CodexProcessChecker(() => [new(name, true)], false).EnsureStopped();
    }

    [Theory]
    [InlineData("ChatGPT")]
    [InlineData("CHATGPT.EXE")]
    public void WindowsChatGptName_PreservesScopeAndMetadataGuards(string name)
    {
        new CodexProcessChecker(() => [new(name, false)], true).EnsureStopped();
        var error = Assert.Throws<CodexProcessException>(() => new CodexProcessChecker(() => [new(name, null)], true).EnsureStopped());
        Assert.False(error.Running);
    }

    [Fact]
    public void EmptyEnumeration_Closed()
    {
        new CodexProcessChecker(() => []).EnsureStopped();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedEnumeration_IsUnknown(bool permission)
    {
        var checker = new CodexProcessChecker(() => throw (permission ? new UnauthorizedAccessException("secret") : new InvalidOperationException("secret")));
        var error = Assert.Throws<CodexProcessException>(checker.EnsureStopped);
        Assert.False(error.Running);
        Assert.DoesNotContain("secret", error.ToString());
        Assert.Contains("Не удалось проверить", error.Message);
    }

    [Fact]
    public void OtherScope_ExcludedEvenWhenNameUnavailable()
    {
        new CodexProcessChecker(() => [new("codex", false), new("", false)]).EnsureStopped();
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("")]
    public void UnavailableMetadata_IsUnknown(string name)
    {
        var error = Assert.Throws<CodexProcessException>(() => new CodexProcessChecker(() => [new(name, null)]).EnsureStopped());
        Assert.False(error.Running);
    }

    [Fact]
    public void KnownRunning_TakesPriorityOverUnknown()
    {
        var error = Assert.Throws<CodexProcessException>(() => new CodexProcessChecker(() => [new("", null), new("codex", true)]).EnsureStopped());
        Assert.True(error.Running);
    }
}
