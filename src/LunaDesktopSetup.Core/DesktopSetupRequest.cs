namespace LunaDesktopSetup.Core;

public sealed record DesktopSetupRequest(string BaseUrl, string ApiKey, bool ReuseSavedKey, bool InstallPlugin)
{
    public bool NativeUsageOnly { get; init; }

    public bool InstallTray { get; init; }

    public bool AutoStartTray { get; init; }

    public bool ActivateProvider { get; init; } = true;

    public override string ToString()
    {
        return $"{nameof(DesktopSetupRequest)} {{ ReuseSavedKey = {ReuseSavedKey}, InstallPlugin = {InstallPlugin} }}";
    }
}
