using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using OpencodeEtProxy.Processes;

namespace LunaDesktopSetup.Core;

public sealed class WindowsDesktopLocator : IDesktopLocator
{
    private readonly IProcessRunner processRunner;

    public WindowsDesktopLocator(IProcessRunner processRunner)
    {
        this.processRunner = processRunner;
    }

    public async Task<DesktopInstallation?> LocateAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        const string command = "$ErrorActionPreference='Stop'; Get-AppxPackage -Name OpenAI.Codex | Sort-Object Version -Descending | Select-Object -First 1 InstallLocation | ConvertTo-Json -Compress";
        try
        {
            var result = await processRunner.RunAsync(powershell, ["-NoProfile", "-NonInteractive", "-Command", command], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), null, TimeSpan.FromSeconds(15), cancellationToken);
            if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                using var document = JsonDocument.Parse(result.StandardOutput);
                var root = document.RootElement.GetProperty("InstallLocation").GetString();
                var installation = root is null ? null : ReadInstallation(root);
                if (installation is not null)
                {
                    return installation;
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
        }

        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    var root = path is null ? null : Path.GetDirectoryName(Path.GetDirectoryName(path));
                    var installation = root is null ? null : ReadInstallation(root);
                    if (installation is not null)
                    {
                        return installation;
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }

        try
        {
            var windowsApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
            return Directory.EnumerateDirectories(windowsApps, "OpenAI.Codex_*_x64__*").Select(ReadInstallation).Where(installation => installation is not null).OrderByDescending(installation => Version.TryParse(installation!.Version, out var version) ? version : new Version()).FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static DesktopInstallation? ReadInstallation(string root)
    {
        try
        {
            var manifest = XDocument.Load(Path.Combine(root, "AppxManifest.xml"));
            var identity = manifest.Root?.Elements().FirstOrDefault(element => element.Name.LocalName == "Identity");
            if ((string?)identity?.Attribute("Name") != "OpenAI.Codex")
            {
                return null;
            }

            var application = manifest.Descendants().FirstOrDefault(element => element.Name.LocalName == "Application" && (string?)element.Attribute("Id") == "App");
            var relative = (string?)application?.Attribute("Executable");
            var version = (string?)identity?.Attribute("Version");
            if (relative is null || version is null)
            {
                return null;
            }

            var executable = Path.GetFullPath(Path.Combine(root, relative));
            var cli = Path.Combine(root, "app", "resources", "codex.exe");
            if (!File.Exists(executable) || !File.Exists(cli))
            {
                return null;
            }

            return new DesktopInstallation(version, cli, executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            return null;
        }
    }
}
