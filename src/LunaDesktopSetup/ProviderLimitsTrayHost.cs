using System.Drawing;
using System.Text.Json;
using LunaDesktopSetup.Core;
using OpencodeEtProxy.Codex;
using Forms = System.Windows.Forms;

namespace LunaDesktopSetup;

public sealed class ProviderLimitsTrayHost : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<JsonElement>> readUsage;
    private readonly Action openSetup;
    private readonly Action<string> showDetails;
    private readonly TimeSpan refreshInterval;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Forms.NotifyIcon notifyIcon;
    private readonly Forms.ContextMenuStrip menu;
    private readonly Forms.ToolStripMenuItem summaryItem;
    private readonly Forms.ToolStripMenuItem refreshItem;
    private Task refreshLoop = Task.CompletedTask;
    private Task activeRefresh = Task.CompletedTask;
    private Icon icon;
    private ProviderLimitsTrayDisplay display = ProviderLimitsTrayDisplay.FromUsage(JsonSerializer.SerializeToElement(new { status = "unavailable" }));
    private bool started;
    private bool disposed;

    public ProviderLimitsTrayHost(Func<CancellationToken, Task<JsonElement>> readUsage, Action openSetup, Action<string> showDetails, TimeSpan refreshInterval)
    {
        this.readUsage = readUsage;
        this.openSetup = openSetup;
        this.showDetails = showDetails;
        this.refreshInterval = refreshInterval;
        icon = ProviderLimitsTrayIcon.Create(null);
        menu = new Forms.ContextMenuStrip();
        menu.Items.Add(new Forms.ToolStripMenuItem(CustomProviderLimits.DisplayName) { Enabled = false });
        summaryItem = new Forms.ToolStripMenuItem("Получаем лимиты…") { Enabled = false };
        menu.Items.Add(summaryItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        refreshItem = new Forms.ToolStripMenuItem("Обновить");
        refreshItem.Click += async (_, _) => await RefreshAsync();
        menu.Items.Add(refreshItem);
        menu.Items.Add("Сведения о лимитах", null, (_, _) => this.showDetails(display.Details));
        menu.Items.Add("Настройки провайдера…", null, (_, _) =>
        {
            try
            {
                this.openSetup();
            }
            catch
            {
                this.showDetails("Не удалось открыть настройки провайдера. Запустите CodexCustomProvider вручную.");
            }
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));
        notifyIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = CustomProviderLimits.DisplayName + "\nОбновление…",
            ContextMenuStrip = menu,
            Visible = true
        };
        notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                menu.Show(Forms.Cursor.Position);
            }
        };
    }

    public event EventHandler? ExitRequested;

    public ProviderLimitsTrayDisplay Display => display;

    public string TooltipText => notifyIcon.Text;

    public bool IsVisible => !disposed && notifyIcon.Visible;

    public void Start()
    {
        if (!started && !disposed)
        {
            started = true;
            refreshLoop = RunRefreshLoopAsync();
        }
    }

    public Task RefreshAsync()
    {
        if (disposed)
        {
            return Task.CompletedTask;
        }

        if (activeRefresh.IsCompleted)
        {
            activeRefresh = ReadAndRenderAsync();
        }

        return activeRefresh;

        async Task ReadAndRenderAsync()
        {
            refreshItem.Enabled = false;
            refreshItem.Text = "Обновление…";
            try
            {
                var snapshot = await readUsage(cancellation.Token);
                if (!disposed)
                {
                    Apply(ProviderLimitsTrayDisplay.FromUsage(snapshot));
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch
            {
                if (!disposed)
                {
                    Apply(ProviderLimitsTrayDisplay.FromUsage(JsonSerializer.SerializeToElement(new { status = "unavailable" })));
                }
            }
            finally
            {
                if (!disposed)
                {
                    refreshItem.Enabled = true;
                    refreshItem.Text = "Обновить";
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        await cancellation.CancelAsync();
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        try
        {
            await refreshLoop;
            await activeRefresh;
        }
        finally
        {
            menu.Dispose();
            icon.Dispose();
            cancellation.Dispose();
        }
    }

    private async Task RunRefreshLoopAsync()
    {
        using var timer = new PeriodicTimer(refreshInterval);
        try
        {
            do
            {
                await RefreshAsync();
            }
            while (await timer.WaitForNextTickAsync(cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private void Apply(ProviderLimitsTrayDisplay next)
    {
        var replacement = ProviderLimitsTrayIcon.Create(next.Percent);
        try
        {
            notifyIcon.Icon = replacement;
        }
        catch
        {
            replacement.Dispose();
            throw;
        }

        var previous = icon;
        icon = replacement;
        previous.Dispose();
        display = next;
        notifyIcon.Text = next.TooltipText;
        summaryItem.Text = next.RemainingText + " · " + next.AmountText;
    }
}
