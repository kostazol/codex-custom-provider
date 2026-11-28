using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace OpencodeEtProxy.Storage;

public sealed class SecureStorage
{
    public void EnsureProtectedDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }

        RunIcacls(path, $"*{GetCurrentUserSid()}:(OI)(CI)(F)", "*S-1-5-18:(OI)(CI)(F)");
    }

    public void ProtectFile(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        RunIcacls(path, $"*{GetCurrentUserSid()}:(F)", "*S-1-5-18:(F)");
    }

    [SupportedOSPlatform("windows")]
    private static string GetCurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Не удалось определить SID текущего пользователя.");
    }

    private static void RunIcacls(string path, string userGrant, string systemGrant)
    {
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = "icacls.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { path, "/inheritance:r", "/grant:r", userGrant, systemGrant }
        });
        if (process is null)
        {
            throw new InvalidOperationException("Не удалось запустить icacls.exe.");
        }

        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException("Не удалось ограничить ACL служебного каталога.");
        }
    }
}
