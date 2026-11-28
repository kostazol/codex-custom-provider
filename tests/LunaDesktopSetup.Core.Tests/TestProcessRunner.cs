using System.Collections.Concurrent;
using OpencodeEtProxy.Processes;

namespace LunaDesktopSetup.Core.Tests;

internal sealed class TestProcessRunner : IProcessRunner
{
    public TestProcessRunner(Func<ProcessInvocation, CancellationToken, Task<ProcessResult>> handler)
    {
        Handler = handler;
    }

    public ConcurrentQueue<ProcessInvocation> Calls { get; } = new();

    public Func<ProcessInvocation, CancellationToken, Task<ProcessResult>> Handler { get; set; }

    public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var invocation = new ProcessInvocation(executable, arguments.ToArray(), workingDirectory, environment, timeout);
        Calls.Enqueue(invocation);
        return Handler(invocation, cancellationToken);
    }

    public Task<int> RunInteractiveAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("Проверяемая установка не должна запускать интерактивный процесс.");
    }
}
