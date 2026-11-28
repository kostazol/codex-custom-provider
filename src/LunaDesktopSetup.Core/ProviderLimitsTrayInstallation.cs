using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpencodeEtProxy.Storage;

namespace LunaDesktopSetup.Core;

public sealed class ProviderLimitsTrayInstallation
{
    private const string Ownership = "CodexCustomProvider tray installation v1";
    private readonly DesktopSetupPaths paths;
    private readonly IProviderLimitsTrayStartup providerLimitsTrayStartup;
    private readonly AtomicFileWriter atomicFileWriter = new();

    public ProviderLimitsTrayInstallation(DesktopSetupPaths paths, IProviderLimitsTrayStartup providerLimitsTrayStartup)
    {
        this.paths = paths;
        this.providerLimitsTrayStartup = providerLimitsTrayStartup;
    }

    public TraySetupState ReadState(string sourceExecutable)
    {
        var record = ReadRecord(paths);
        var running = ProviderLimitsTraySession.IsRunning(paths);
        if (record is null)
        {
            return new TraySetupState(false, running, false, false);
        }

        var executable = ExecutablePath(paths, record.Sha256);
        LunaPrivateProfile.RejectLinks(executable);
        var exists = File.Exists(executable);
        if (exists && Hash(File.ReadAllBytes(executable)) != record.Sha256)
        {
            throw new DesktopSetupException("Файлы индикатора изменены вручную. Обратитесь за помощью перед обновлением.");
        }

        var command = ReadOwnedStartup();
        return new TraySetupState(true, running, command is not null, exists && File.Exists(sourceExecutable) && Hash(File.ReadAllBytes(sourceExecutable)) == record.Sha256);
    }

    public async Task InstallAsync(string sourceExecutable, bool autoStart, CancellationToken cancellationToken)
    {
        ReadRecord(paths);
        ReadOwnedStartup();
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = await File.ReadAllBytesAsync(sourceExecutable, cancellationToken);
        var hash = Hash(bytes);
        var executable = ExecutablePath(paths, hash);
        LunaPrivateProfile.RejectLinks(executable);
        var storage = new SecureStorage();
        storage.EnsureProtectedDirectory(Path.GetDirectoryName(executable)!);
        if (File.Exists(executable))
        {
            if (Hash(await File.ReadAllBytesAsync(executable, cancellationToken)) != hash)
            {
                throw new DesktopSetupException("Файлы индикатора изменены вручную. Обратитесь за помощью перед обновлением.");
            }
        }
        else
        {
            atomicFileWriter.Write(executable, bytes, true);
        }

        storage.EnsureProtectedDirectory(Path.GetDirectoryName(SettingsPath(paths))!);
        atomicFileWriter.Write(SettingsPath(paths), JsonSerializer.SerializeToUtf8Bytes(new ProviderLimitsTrayInstallationRecord(Ownership, hash)), true);
        SetAutoStart(autoStart);
        await ProviderLimitsTraySession.StopAsync(paths, cancellationToken);
    }

    public void SetAutoStart(bool enabled)
    {
        if (ReadRecord(paths) is null)
        {
            throw new DesktopSetupException("Сначала установите индикатор лимитов.");
        }
        var previous = ReadOwnedStartup();
        if (enabled)
        {
            var executable = InstalledExecutable(paths);
            providerLimitsTrayStartup.WriteCommand("\"" + executable + "\" --limits-tray");
        }
        else if (previous is not null)
        {
            providerLimitsTrayStartup.Remove();
        }
    }

    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        var record = ReadRecord(paths);
        if (record is not null && ReadOwnedStartup() is not null)
        {
            providerLimitsTrayStartup.Remove();
        }

        await ProviderLimitsTraySession.StopAndRemoveAsync(paths, cancellationToken);
        var settings = SettingsPath(paths);
        if (File.Exists(settings))
        {
            File.Delete(settings);
        }

        var directory = Path.GetDirectoryName(settings)!;
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
        }
    }

    public static string InstalledExecutable(DesktopSetupPaths paths)
    {
        var record = ReadRecord(paths) ?? throw new DesktopSetupException("Сначала установите индикатор лимитов.");
        var executable = ExecutablePath(paths, record.Sha256);
        LunaPrivateProfile.RejectLinks(executable);
        if (!File.Exists(executable) || Hash(File.ReadAllBytes(executable)) != record.Sha256)
        {
            throw new DesktopSetupException("Файлы индикатора недоступны или изменены. Повторите установку индикатора.");
        }

        return executable;
    }

    private string? ReadOwnedStartup()
    {
        var command = providerLimitsTrayStartup.ReadCommand();
        if (command is null)
        {
            return null;
        }

        var root = Path.GetFullPath(Path.Combine(paths.WorkingDirectory, "application")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var pattern = "^\"" + Regex.Escape(root) + "[0-9a-f]{64}" + Regex.Escape(Path.DirectorySeparatorChar + "CodexCustomProvider.exe") + "\" --limits-tray$";
        if (!Regex.IsMatch(command, pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
        {
            throw new DesktopSetupException("Настройка автозапуска изменена вручную. Обратитесь за помощью перед её изменением.");
        }

        return command;
    }

    private static ProviderLimitsTrayInstallationRecord? ReadRecord(DesktopSetupPaths paths)
    {
        var settings = SettingsPath(paths);
        LunaPrivateProfile.RejectLinks(settings);
        if (!File.Exists(settings))
        {
            return null;
        }

        try
        {
            var record = JsonSerializer.Deserialize<ProviderLimitsTrayInstallationRecord>(File.ReadAllBytes(settings));
            if (record is { Owner: Ownership, Sha256: not null } && Regex.IsMatch(record.Sha256, "^[0-9a-f]{64}$", RegexOptions.CultureInvariant))
            {
                return record;
            }
        }
        catch (JsonException)
        {
        }

        throw new DesktopSetupException("Установочные данные индикатора изменены вручную. Обратитесь за помощью перед повторной настройкой.");
    }

    private static string SettingsPath(DesktopSetupPaths paths)
    {
        return Path.Combine(paths.WorkingDirectory, "tray", "settings.json");
    }

    private static string ExecutablePath(DesktopSetupPaths paths, string hash)
    {
        return Path.Combine(paths.WorkingDirectory, "application", hash, "CodexCustomProvider.exe");
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
