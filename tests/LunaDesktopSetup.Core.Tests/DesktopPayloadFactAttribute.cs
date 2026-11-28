namespace LunaDesktopSetup.Core.Tests;

internal sealed class DesktopPayloadFactAttribute : FactAttribute
{
    public DesktopPayloadFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUNA_SETUP_PAYLOAD")) || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LUNA_SETUP_DESKTOP_CLI")))
        {
            Skip = "Для изолированной проверки настоящего Desktop CLI нужны LUNA_SETUP_PAYLOAD и LUNA_SETUP_DESKTOP_CLI в Windows.";
        }

        Timeout = 180_000;
    }
}
