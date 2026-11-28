namespace LunaDesktopSetup.Core;

internal sealed record PluginInstallRecovery(string CodexHome, byte[]? OriginalConfig, string Destination, string Backup, bool HadPrevious);
