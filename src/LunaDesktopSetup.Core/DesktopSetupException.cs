namespace LunaDesktopSetup.Core;

internal sealed class DesktopSetupException : Exception
{
    public DesktopSetupException(string message, Exception? innerException = null, int? exitCode = null) : base(message, innerException)
    {
        ExitCode = exitCode;
    }

    public int? ExitCode { get; }
    public bool RequiresDesktopClosed { get; init; }
}
