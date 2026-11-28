using System.Text.Json;
using OpencodeEtProxy.Storage;

namespace LunaDesktopSetup.Core;

internal sealed class DesktopLifecycleJournal
{
    private readonly DesktopSetupPaths paths;
    private readonly string path;

    public DesktopLifecycleJournal(DesktopSetupPaths paths)
    {
        this.paths = paths;
        path = Path.Combine(paths.WorkingDirectory, "recovery", "reset-intent.json");
    }

    public bool Exists => File.Exists(path);

    public void Begin(DesktopLifecycleAction action, bool syncProviderKey)
    {
        if (Exists)
        {
            throw new DesktopSetupException("Предыдущее действие настройки ещё не завершено. Повторите нужное действие.");
        }

        var directory = Path.GetDirectoryName(path)!;
        LunaPrivateProfile.RejectLinks(directory);
        new SecureStorage().EnsureProtectedDirectory(directory);
        new AtomicFileWriter().Write(path, JsonSerializer.SerializeToUtf8Bytes(new DesktopLifecycleIntent(2, paths, action, syncProviderKey, false)), true);
    }

    public void MarkKeyCommitted()
    {
        var intent = Read();
        if (intent.Action != DesktopLifecycleAction.SaveKey)
        {
            throw new DesktopSetupException("Не удалось завершить сохранение ключа. Повторите действие.");
        }

        new AtomicFileWriter().Write(path, JsonSerializer.SerializeToUtf8Bytes(intent with { KeyCommitted = true }), true);
    }

    public DesktopLifecycleIntent Read()
    {
        LunaPrivateProfile.RejectLinks(path);
        var intent = JsonSerializer.Deserialize<DesktopLifecycleIntent>(File.ReadAllBytes(path));
        if (intent?.Version is not (1 or 2) || !Enum.IsDefined(intent.Action) || intent.Version == 1 && (intent.Action != DesktopLifecycleAction.LegacyReset || intent.SyncProviderKey || intent.KeyCommitted) || intent.Version == 2 && intent.Action == DesktopLifecycleAction.LegacyReset || intent.Action != DesktopLifecycleAction.SaveKey && (intent.SyncProviderKey || intent.KeyCommitted) || intent.Paths is null || !Same(intent.Paths.CodexHome, paths.CodexHome) || !Same(intent.Paths.PrivateProfileHome, paths.PrivateProfileHome) || !Same(intent.Paths.PackageRoot, paths.PackageRoot) || !Same(intent.Paths.WorkingDirectory, paths.WorkingDirectory) || !Same(intent.Paths.UserProfile, paths.UserProfile))
        {
            throw new DesktopSetupException("Не удалось продолжить изменение настроек. Обратитесь за помощью.");
        }

        return intent;

        static bool Same(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Complete()
    {
        File.Delete(path);
    }
}
