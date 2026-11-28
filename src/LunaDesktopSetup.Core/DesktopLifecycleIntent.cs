namespace LunaDesktopSetup.Core;

internal sealed record DesktopLifecycleIntent(int Version, DesktopSetupPaths Paths, DesktopLifecycleAction Action, bool SyncProviderKey, bool KeyCommitted);
