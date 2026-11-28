using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy.Tests.Codex;

internal sealed class NoopCodexPluginInstaller : ICodexPluginInstaller
{
    public int InstallCalls { get; private set; }
    public int UninstallCalls { get; private set; }

    public Task InstallAsync(string? codexHome, Uri endpoint, CancellationToken cancellationToken)
    {
        InstallCalls++;
        return Task.CompletedTask;
    }

    public Task UninstallAsync(string? codexHome, CancellationToken cancellationToken)
    {
        UninstallCalls++;
        return Task.CompletedTask;
    }
}
