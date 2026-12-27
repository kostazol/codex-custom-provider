namespace LunaDesktopSetup.Core;

public sealed record ProviderSetupState(string? BaseUrl, bool HasSavedKey, bool IsConfigured, bool IsActive)
{
    public bool StatusKnown { get; init; } = true;
    public bool HasNativeUsage { get; init; }
    public bool HasManagedCatalogUrl { get; init; }
    public bool HasLocalCatalogOverride { get; init; }
    public bool NeedsCatalogUpgrade { get; init; }
}
