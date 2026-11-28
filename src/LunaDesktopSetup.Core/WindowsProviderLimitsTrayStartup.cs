using Microsoft.Win32;

namespace LunaDesktopSetup.Core;

public sealed class WindowsProviderLimitsTrayStartup : IProviderLimitsTrayStartup
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CodexCustomProvider";

    public string? ReadCommand()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null or string ? (string?)value : throw new DesktopSetupException("Настройка автозапуска изменена вручную. Обратитесь за помощью перед её изменением.");
    }

    public void WriteCommand(string command)
    {
        if (command.Length > 260)
        {
            throw new DesktopSetupException("Путь к приложению слишком длинный для автозапуска. Отключите флажок «Автозапуск» и повторите установку.");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new DesktopSetupException("Автозапуск индикатора доступен в Windows.");
        }

        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true);
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    public void Remove()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, true);
            key?.DeleteValue(ValueName, false);
        }
    }
}
