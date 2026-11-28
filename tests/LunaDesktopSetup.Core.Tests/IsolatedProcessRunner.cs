using OpencodeEtProxy.Processes;

namespace LunaDesktopSetup.Core.Tests;

internal sealed class IsolatedProcessRunner : IProcessRunner
{
    private readonly IProcessRunner processRunner;
    private readonly string profile;

    public IsolatedProcessRunner(IProcessRunner processRunner, string profile)
    {
        this.processRunner = processRunner;
        this.profile = profile;
    }

    public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var childEnvironment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                childEnvironment[pair.Key] = pair.Value;
            }
        }

        childEnvironment["HOME"] = profile;
        childEnvironment["USERPROFILE"] = profile;
        childEnvironment["APPDATA"] = profile;
        childEnvironment["LOCALAPPDATA"] = profile;
        childEnvironment["CODEXLB_API_KEY"] = "";
        childEnvironment["CODEX_API_KEY"] = "";
        childEnvironment["CODEX_ACCESS_TOKEN"] = "";
        childEnvironment["OPENAI_API_KEY"] = "";
        return processRunner.RunAsync(executable, arguments, workingDirectory, childEnvironment, timeout, cancellationToken);
    }

    public Task<int> RunInteractiveAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("Изолированная проверка не должна запускать интерактивный процесс.");
    }
}
