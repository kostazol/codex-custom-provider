using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Threading;
using LunaDesktopSetup.Core;
using LunaDesktopSetup.Core.Tests;

namespace LunaDesktopSetup.Tests;

public sealed class ProviderLimitsTrayHostTests
{
    [Fact]
    public void NativeTray_RefreshesAutomaticallyClearsFailuresRecoversAndCancelsOnExit()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            _ = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await ExerciseAsync();
                }
                catch (Exception error)
                {
                    failure = error;
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        static async Task ExerciseAsync()
        {
            var reads = 0;
            var active = 0;
            var maximumActive = 0;
            var block = false;
            var enteredBlockedRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var host = new ProviderLimitsTrayHost(async token =>
            {
                active++;
                maximumActive = Math.Max(maximumActive, active);
                try
                {
                    if (block)
                    {
                        enteredBlockedRead.TrySetResult();
                        await Task.Delay(Timeout.Infinite, token);
                    }

                    await Task.Delay(10, token);
                    reads++;
                    if (reads == 3)
                    {
                        throw new InvalidOperationException("PRIVATE_BODY synthetic-key");
                    }

                    var percent = reads switch { 1 => 100, 2 => 25, _ => 0 };
                    return JsonSerializer.SerializeToElement(new
                    {
                        status = "ok",
                        fetchedAt = DateTimeOffset.UtcNow,
                        limits = new[] { new { type = "cost_usd", max = 10_000_000, remaining = percent * 100_000, remainingPercent = percent } }
                    });
                }
                finally
                {
                    active--;
                }
            }, () => throw new InvalidOperationException("Unexpected settings launch."), _ => throw new InvalidOperationException("Unexpected dialog."), TimeSpan.FromMilliseconds(80));

            Assert.True(host.IsVisible);
            host.Start();
            await WaitUntilAsync(() => host.Display.Percent == 100);
            Assert.Contains("100%", host.TooltipText);
            await WaitUntilAsync(() => host.Display.Percent == 25);
            await WaitUntilAsync(() => host.Display.RemainingText == "Лимиты недоступны");
            Assert.Equal("—", host.Display.AmountText);
            Assert.DoesNotContain("PRIVATE_BODY", host.TooltipText);
            await WaitUntilAsync(() => host.Display.Percent == 0);
            Assert.Equal("0,00 USD", host.Display.AmountText);
            var first = host.RefreshAsync();
            var second = host.RefreshAsync();
            Assert.Same(first, second);
            await Task.WhenAll(first, second);
            Assert.Equal(1, maximumActive);
            block = true;
            _ = host.RefreshAsync();
            await enteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await host.DisposeAsync();
            Assert.False(host.IsVisible);
            Assert.Equal(0, active);

            using var environment = new SetupTestEnvironment();
            var snapshot = JsonSerializer.SerializeToElement(new
            {
                status = "ok",
                limits = new[]
                {
                    new
                    {
                        type = "cost_usd",
                        max = 10_000_000,
                        remaining = 5_000_000,
                        remainingPercent = 50
                    }
                }
            });
            for (var cycle = 0; cycle < 10; cycle++)
            {
                await using var session = ProviderLimitsTraySession.TryStart(environment.Paths, _ => { });
                Assert.NotNull(session);
                await using var restartedHost = new ProviderLimitsTrayHost(_ => Task.FromResult(snapshot), () => throw new InvalidOperationException("Unexpected settings launch."), _ => throw new InvalidOperationException("Unexpected dialog."), TimeSpan.FromMinutes(1));
                restartedHost.Start();
                await WaitUntilAsync(() => restartedHost.Display.Percent == 50);
                Assert.True(restartedHost.IsVisible);
                Assert.True(await ProviderLimitsTraySession.RefreshExistingAsync(environment.Paths, CancellationToken.None));
                await restartedHost.DisposeAsync();
                await session.DisposeAsync();
                Assert.False(restartedHost.IsVisible);
                Assert.False(ProviderLimitsTraySession.IsRunning(environment.Paths));
            }

            static async Task WaitUntilAsync(Func<bool> condition)
            {
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (!condition())
                {
                    Assert.True(DateTime.UtcNow < deadline, "The native tray did not reach the expected state.");
                    await Task.Delay(1);
                }
            }
        }
    }
}
