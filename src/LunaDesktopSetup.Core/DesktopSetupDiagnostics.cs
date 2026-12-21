using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LunaDesktopSetup.Core;

internal static class DesktopSetupDiagnostics
{
    public static string? TryFormat(string operation, string? stage, Exception error)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var report = new StringBuilder();
            report.AppendLine($"UTC: {now:O}");
            report.AppendLine($"Version: {typeof(DesktopSetupService).Assembly.GetName().Version}");
            report.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
            report.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
            report.AppendLine($"Operation: {operation}");
            if (stage is not null)
            {
                report.AppendLine($"Stage: {stage}");
            }

            // Exception messages, data and process output may contain keys or configuration values.
            var pending = new Queue<Exception>();
            pending.Enqueue(error);
            for (var index = 0; index < 12 && pending.TryDequeue(out var cause); index++)
            {
                report.AppendLine($"Exception: {cause.GetType().FullName} (HRESULT 0x{cause.HResult:X8})");
                switch (cause)
                {
                    case JsonException json:
                        report.AppendLine($"JSON line: {json.LineNumber}; byte position: {json.BytePositionInLine} (zero-based)");
                        break;
                    case HttpRequestException http:
                        report.AppendLine($"HTTP status: {(int?)http.StatusCode}; transport: {http.HttpRequestError}");
                        break;
                    case Win32Exception native:
                        report.AppendLine($"Win32 code: {native.NativeErrorCode}");
                        break;
                    case DesktopSetupException { ExitCode: { } exitCode }:
                        report.AppendLine($"Process exit code: {exitCode}");
                        break;
                }

                foreach (var frame in new StackTrace(cause, true).GetFrames().Take(48))
                {
                    var method = frame.GetMethod();
                    report.AppendLine($"  at {method?.DeclaringType?.FullName}.{method?.Name} ({Path.GetFileName(frame.GetFileName())}:{frame.GetFileLineNumber()})");
                }

                if (cause is AggregateException aggregate)
                {
                    foreach (var inner in aggregate.InnerExceptions.Take(12))
                    {
                        pending.Enqueue(inner);
                    }
                }
                else if (cause.InnerException is { } inner)
                {
                    pending.Enqueue(inner);
                }
            }

            return report.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
