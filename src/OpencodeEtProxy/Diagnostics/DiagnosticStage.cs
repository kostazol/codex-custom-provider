namespace OpencodeEtProxy.Diagnostics;

public enum DiagnosticStage
{
    Arguments,
    ResolvePaths,
    ResolveCredential,
    CodexPreflight,
    ModelsEndpoint,
    ModelSelection,
    ConfigWrite,
    CodexConfigure,
    CodexPlugin,
    Status,
    Uninstall,
    Rollback,
    UsageEndpoint
}
