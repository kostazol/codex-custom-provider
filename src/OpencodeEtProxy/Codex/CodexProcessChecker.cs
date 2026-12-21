using System.Diagnostics;

namespace OpencodeEtProxy.Codex;

public sealed class CodexProcessChecker(Func<IEnumerable<CodexProcessInfo>>? enumerate = null, bool? windows = null) : ICodexProcessChecker
{
    public void EnsureStopped()
    {
        var unknown = false;
        var running = false;
        try
        {
            foreach (var process in (enumerate ?? Enumerate)())
            {
                if (process.InScope == false)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(process.Name))
                {
                    unknown = true;
                    continue;
                }

                if (IsClientProcess(process.Name))
                {
                    running |= process.InScope == true;
                    unknown |= process.InScope is null;
                }
            }
        }
        catch (Exception)
        {
            unknown = true;
        }

        if (running || unknown)
        {
            throw new CodexProcessException(running);
        }
    }

    public static bool IsWindowsClientProcess(string name)
    {
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return string.Equals(name, "ChatGPT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "codex", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "codex-app-server", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsClientProcess(string name)
    {
        return (windows ?? OperatingSystem.IsWindows()) ? IsWindowsClientProcess(name) :
            name is "codex" or "Codex" or "codex-app-server" or "Codex Helper" or "Codex Helper (GPU)" or "Codex Helper (Renderer)" or "Codex Helper (Plugin)";
    }

    private static IEnumerable<CodexProcessInfo> Enumerate()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException();
        }

        using var current = Process.GetCurrentProcess();
        var session = OperatingSystem.IsWindows() ? current.SessionId : 0;
        var uid = OperatingSystem.IsLinux() ? ReadUid("self") : null;
        var processes = Process.GetProcesses();
        if (processes.Length == 0)
        {
            throw new InvalidOperationException();
        }

        var result = new List<CodexProcessInfo>();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (OperatingSystem.IsWindows() && process.SessionId != session)
                    {
                        continue;
                    }

                    if (OperatingSystem.IsLinux() && ReadUid(process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)) != uid)
                    {
                        continue;
                    }

                    var name = process.ProcessName;
                    if (OperatingSystem.IsLinux() && name == "codex-app-serve")
                    {
                        name = Path.GetFileName(new FileInfo($"/proc/{process.Id}/exe").LinkTarget ?? throw new IOException());
                    }

                    result.Add(new CodexProcessInfo(name, true));
                }
                catch (Exception)
                {
                    try
                    {
                        if (process.HasExited)
                        {
                            continue;
                        }
                    }
                    catch (Exception)
                    {
                    }

                    result.Add(new CodexProcessInfo(string.Empty, null));
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        return result;
    }

    private static string ReadUid(string pid)
    {
        var line = File.ReadLines($"/proc/{pid}/status").First(value => value.StartsWith("Uid:", StringComparison.Ordinal));
        return line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1];
    }
}
