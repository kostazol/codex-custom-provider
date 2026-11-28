namespace LunaDesktopSetup.Core;

public sealed record TraySetupState(bool IsInstalled, bool IsRunning, bool AutoStart, bool IsCurrent)
{
    public bool StatusKnown { get; init; } = true;
}
