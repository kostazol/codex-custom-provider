namespace OpencodeEtProxy.Codex;

public enum CodexHookFailure
{
    NotLoaded,
    Disabled
}

public sealed class CodexHookException(CodexHookFailure failure) : InvalidOperationException
{
    public CodexHookFailure Failure { get; } = failure;
}
