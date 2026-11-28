namespace LunaDesktopSetup.Core;

public sealed record ProviderSetupState(string? BaseUrl, bool HasSavedKey, bool IsConfigured, bool IsActive)
{
    public bool StatusKnown { get; init; } = true;
}
