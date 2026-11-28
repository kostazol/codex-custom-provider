namespace LunaDesktopSetup.Core;

public sealed record PluginSetupState(bool IsInstalled, string? InstalledVersion, string? AvailableVersion);
