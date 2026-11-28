namespace OpencodeEtProxy.Tests.Processes;

public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Windows cmd.exe.";
        }
    }
}
