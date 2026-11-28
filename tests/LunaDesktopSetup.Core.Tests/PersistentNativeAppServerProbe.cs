using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;

namespace LunaDesktopSetup.Core.Tests;

internal sealed class PersistentNativeAppServerProbe : IAsyncDisposable
{
    private readonly Process process;
    private readonly CancellationTokenSource outputCancellation = new();
    private readonly Task errorDrain;
    private readonly ConcurrentQueue<string> errorLines = new();
    private int requestId;
    private bool disposed;

    private PersistentNativeAppServerProbe(Process process)
    {
        this.process = process;
        errorDrain = DrainErrorsAsync();

        async Task DrainErrorsAsync()
        {
            while (await process.StandardError.ReadLineAsync(outputCancellation.Token) is { } line)
            {
                errorLines.Enqueue(line);
                while (errorLines.Count > 20)
                {
                    errorLines.TryDequeue(out _);
                }
            }
        }
    }

    public string DiagnosticTail => string.Join(Environment.NewLine, errorLines);

    public static async Task<PersistentNativeAppServerProbe> StartAsync(string executable, DesktopSetupPaths paths, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = paths.UserProfile,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("app-server");
        start.ArgumentList.Add("--stdio");
        var inherited = new HashSet<string>(["PATH", "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT", "TEMP", "TMP"], StringComparer.OrdinalIgnoreCase);
        foreach (var name in start.Environment.Keys.ToArray())
        {
            if (!inherited.Contains(name))
            {
                start.Environment.Remove(name);
            }
        }

        start.Environment["CODEX_HOME"] = paths.CodexHome;
        start.Environment["LUNA_CODEX_HOME"] = paths.PrivateProfileHome;
        start.Environment["HOME"] = paths.UserProfile;
        start.Environment["USERPROFILE"] = paths.UserProfile;
        start.Environment["APPDATA"] = paths.UserProfile;
        start.Environment["LOCALAPPDATA"] = paths.UserProfile;
        var process = Process.Start(start) ?? throw new InvalidOperationException("Изолированный App Server не запустился.");
        var probe = new PersistentNativeAppServerProbe(process);
        try
        {
            await probe.RequestAsync("initialize", new
            {
                clientInfo = new { name = "luna_live_service_check", version = "1.0" },
                capabilities = new { experimentalApi = true }
            }, cancellationToken);
            await process.StandardInput.WriteLineAsync("{\"method\":\"initialized\"}".AsMemory(), cancellationToken);
            return probe;
        }
        catch
        {
            await probe.DisposeAsync();
            throw;
        }
    }

    public async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var id = ++requestId;
        var request = JsonSerializer.Serialize(new { id, method, @params = parameters });
        await process.StandardInput.WriteLineAsync(request.AsMemory(), timeout.Token);
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            if (line is null)
            {
                throw new InvalidOperationException("Изолированный App Server завершился до ответа.");
            }

            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            if (!root.TryGetProperty("id", out var responseId) || responseId.ValueKind != JsonValueKind.Number || !responseId.TryGetInt32(out var receivedId) || receivedId != id)
            {
                continue;
            }

            if (root.TryGetProperty("error", out _))
            {
                throw new InvalidOperationException("Изолированный App Server отклонил запрос " + method + ".");
            }

            return root.GetProperty("result").Clone();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
            }

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await outputCancellation.CancelAsync();
            try
            {
                await errorDrain;
            }
            catch (OperationCanceledException)
            {
            }

            outputCancellation.Dispose();
            process.Dispose();
        }
    }
}
