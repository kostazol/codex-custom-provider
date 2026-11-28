namespace LunaDesktopSetup.Core;

public sealed record PrivateProfileSetupState(string? BaseUrl, bool HasSavedKey, bool Exists);
