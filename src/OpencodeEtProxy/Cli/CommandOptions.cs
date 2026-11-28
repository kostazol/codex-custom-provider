namespace OpencodeEtProxy.Cli;

public sealed record CommandOptions(InstallerCommand Command, Uri? BaseUri, string? Model, string? ReasoningEffort, string? CodexHome, bool NoActivate)
{
    public bool Json { get; init; }
    public bool NoPrompt { get; init; }
    public bool Summary { get; init; }
}
