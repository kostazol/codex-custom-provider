namespace LunaDesktopSetup.Core.Tests;

internal sealed class TestTrayStartupRegistration : IProviderLimitsTrayStartup
{
    public string? Command { get; set; }

    public bool FailWrites { get; set; }

    public int Writes { get; private set; }

    public string? ReadCommand()
    {
        return Command;
    }

    public void WriteCommand(string command)
    {
        Writes++;
        if (FailWrites)
        {
            throw new IOException("synthetic startup write failure");
        }

        Command = command;
    }

    public void Remove()
    {
        Command = null;
    }
}
