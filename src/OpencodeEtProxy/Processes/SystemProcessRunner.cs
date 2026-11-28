using System.Diagnostics;

namespace OpencodeEtProxy.Processes;

public sealed class SystemProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var isCommandScript = OperatingSystem.IsWindows() && Path.GetExtension(executable) is ".cmd" or ".bat";
        var startInfo = new ProcessStartInfo
        {
            FileName = isCommandScript ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (isCommandScript)
        {
            startInfo.Arguments = $"/d /s /c \"{BuildCommand(executable, arguments)}\"";
        }
        else
        {
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        if (environment is not null)
        {
            foreach (var item in environment)
            {
                startInfo.Environment[item.Key] = item.Value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Не удалось запустить {executable}.");
        }

        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"Процесс {Path.GetFileName(executable)} превысил timeout {timeout.TotalSeconds:0} секунд.");
        }

        return new ProcessResult(process.ExitCode, await outputTask, await errorTask);
    }

    public async Task<int> RunInteractiveAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(executable, arguments, workingDirectory);
        startInfo.UseShellExecute = false;
        if (environment is not null)
        {
            foreach (var item in environment)
            {
                startInfo.Environment[item.Key] = item.Value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Не удалось запустить {executable}.");
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException($"Процесс {Path.GetFileName(executable)} превысил timeout {timeout.TotalSeconds:0} секунд.");
        }

        return process.ExitCode;
    }

    private static ProcessStartInfo CreateStartInfo(string executable, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var isCommandScript = OperatingSystem.IsWindows() && Path.GetExtension(executable) is ".cmd" or ".bat";
        var startInfo = new ProcessStartInfo { FileName = isCommandScript ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : executable, WorkingDirectory = workingDirectory };
        if (isCommandScript)
        {
            startInfo.Arguments = $"/d /s /c \"{BuildCommand(executable, arguments)}\"";
        }
        else
        {
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        return startInfo;
    }

    private static string BuildCommand(string executable, IReadOnlyList<string> arguments)
    {
        return string.Join(' ', new[] { QuoteCommandArgument(executable) }.Concat(arguments.Select(QuoteCommandArgument)));
    }

    private static string QuoteCommandArgument(string value)
    {
        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
