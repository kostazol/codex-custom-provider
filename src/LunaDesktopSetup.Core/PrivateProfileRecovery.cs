namespace LunaDesktopSetup.Core;

internal sealed record PrivateProfileRecovery(string ProfileHome, byte[]? OriginalConfig, byte[]? OriginalEnv)
{
    public string? StagingHome { get; init; }
}
