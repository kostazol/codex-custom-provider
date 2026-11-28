using OpencodeEtProxy.Codex;

namespace LunaDesktopSetup.Core.Tests;

internal sealed class TestProcessChecker : ICodexProcessChecker
{
    public TestProcessChecker(bool running)
    {
        Running = running;
    }

    public bool Running { get; set; }

    public void EnsureStopped()
    {
        if (Running)
        {
            throw new CodexProcessException(true);
        }
    }
}
