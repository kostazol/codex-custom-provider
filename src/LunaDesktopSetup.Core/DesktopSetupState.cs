namespace LunaDesktopSetup.Core;

public sealed record DesktopSetupState(DesktopInstallation? Desktop, string CodexHome, ProviderSetupState Provider, PrivateProfileSetupState PrivateProfile, PluginSetupState Plugin, bool DesktopRunning, string StatusMessage)
{
    public TraySetupState Tray { get; init; } = new(false, false, false, false);

    public bool HasCustomSetup { get; init; }

    public bool HasSavedKey { get; init; }

    public bool HasLimitsPlugin { get; init; }

    public bool IsNativeProviderActive { get; init; }

    public bool HasPendingNativeSelection { get; init; }
}
