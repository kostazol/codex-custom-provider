namespace OpencodeEtProxy.Diagnostics;

public enum DiagnosticCode
{
    Unknown,
    InvalidArguments,
    TomlSyntax,
    JsonSyntax,
    MissingModel,
    ModelsShape,
    InvalidCredential,
    InteractiveCredentialRequired,
    CodexConfiguration,
    ConfigurationMismatch,
    UninstallConflict,
    UsageUnsupported,
    UsageShape
}
