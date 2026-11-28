namespace LunaDesktopSetup.Core;

public interface IProviderLimitsTrayStartup
{
    string? ReadCommand();

    void WriteCommand(string command);

    void Remove();
}
