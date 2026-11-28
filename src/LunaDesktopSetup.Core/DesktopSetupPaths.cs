using OpencodeEtProxy.Codex;

namespace LunaDesktopSetup.Core;

public sealed record DesktopSetupPaths(string CodexHome, string PrivateProfileHome, string PackageRoot, string WorkingDirectory, string UserProfile)
{
    public static DesktopSetupPaths FromCurrentUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var workingDirectory = Path.Combine(local, "LunaDesktopSetup");
        return new DesktopSetupPaths(CodexConfigurator.ResolveHome(), Path.Combine(local, "OpencodeEtProxy", "LunaLimits", "codex-home"), Path.Combine(workingDirectory, "packages"), workingDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }
}
