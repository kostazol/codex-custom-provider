namespace LunaDesktopSetup.Core;

public sealed record DesktopSetupResult(bool Success, bool ProviderApplied, bool PrivateProfileApplied, bool PluginInstalled, bool ConnectionVerified, string Message)
{
    public bool NativeUsageAvailable { get; init; }
    public string? DiagnosticReport { get; init; }
    public bool RequiresManualLogout { get; init; }
    public bool RequiresDesktopClosed { get; init; }
}
