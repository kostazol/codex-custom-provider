namespace LunaDesktopSetup.Core.Tests;

internal sealed class TestDesktopLocator : IDesktopLocator
{
    public TestDesktopLocator(DesktopInstallation? installation)
    {
        Installation = installation;
    }

    public DesktopInstallation? Installation { get; set; }

    public Func<CancellationToken, Task<DesktopInstallation?>>? Locate { get; set; }

    public Task<DesktopInstallation?> LocateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Locate?.Invoke(cancellationToken) ?? Task.FromResult(Installation);
    }
}
