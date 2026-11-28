namespace LunaDesktopSetup.Core;

public interface IDesktopLocator
{
    Task<DesktopInstallation?> LocateAsync(CancellationToken cancellationToken);
}
