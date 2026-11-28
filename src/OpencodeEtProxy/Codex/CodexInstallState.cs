namespace OpencodeEtProxy.Codex;

internal sealed record CodexInstallState(byte[]? OriginalConfig, byte[]? OriginalEnv, byte[] InstalledConfig, byte[] InstalledEnv);
