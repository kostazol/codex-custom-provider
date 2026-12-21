namespace LunaDesktopSetup.Core;

internal sealed record ProviderLimitsTrayInstallationRecord(string Owner, string Sha256, int? TrayVersion = null, string? SetupSha256 = null, Version? SetupVersion = null);
