using OpencodeEtProxy.Application;
using OpencodeEtProxy.Cli;
using OpencodeEtProxy.Diagnostics;
using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy.Tests.Diagnostics;

public sealed class InvocationDiagnosticsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"OpencodeEtProxy-report-tests-{Guid.NewGuid():N}");
    private readonly StringWriter console = new();

    [Theory]
    [InlineData(true, "CodexRunning")]
    [InlineData(false, "CodexProcessCheckFailed")]
    public void CodexProcessFailure_ConciseConsoleStructuredReport(bool running, string code)
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        diagnostics.Begin(CommandLineParser.Parse([]));
        diagnostics.SetStage(DiagnosticStage.CodexPreflight);
        diagnostics.Report(new CodexProcessException(running));

        Assert.True(diagnostics.HasErrors);
        var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
        Assert.Contains("Stage: CodexPreflight", report);
        Assert.Contains("Code: " + code, report);
        Assert.DoesNotContain("Операция не завершена", console.ToString());
        if (running)
        {
            Assert.Equal("Закройте Codex и повторите запуск." + Environment.NewLine, console.ToString());
        }
        else
        {
            Assert.Contains("Не удалось проверить процессы Codex", console.ToString());
            Assert.Contains(diagnostics.ReportPath, console.ToString());
        }
    }

    [Fact]
    public void CodexPluginFailure_ReportsSafeCliCategoryWithoutRawOutput()
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        diagnostics.Begin(CommandLineParser.Parse(["repair", "--client", "codex"]));
        diagnostics.SetStage(DiagnosticStage.CodexPlugin);
        diagnostics.Report(new CodexPluginCommandException("add", ["Codex Desktop CLI: exit 1, PermissionDenied"]));

        var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
        Assert.Contains("Stage: CodexPlugin", report);
        Assert.Contains("Code: CodexPluginCommandFailed", report);
        Assert.Contains("PermissionDenied", report);
        Assert.DoesNotContain("sk-", report + console);
    }

    [Fact]
    public void DefaultReport_UsesDedicatedOsTempDirectory()
    {
        var diagnostics = new InvocationDiagnostics(console);
        diagnostics.Report(CaptureFailure("secret"));
        var path = Assert.IsType<string>(diagnostics.ReportPath);
        try
        {
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "OpencodeEtProxy-diagnostics") + Path.DirectorySeparatorChar, path);
            Assert.Equal("diagnostic.txt", Path.GetFileName(path));
            Assert.Contains(path, console.ToString());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path) ?? throw new InvalidOperationException(), true);
        }
    }

    [Fact]
    public async Task ReusedSession_ParseFailureGetsFreshInvocationContext()
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        var session = new ConsoleSession(true, true, () => null, new StringWriter(), console, diagnostics);
        await session.RunAsync([], (_, _) => throw CaptureFailure("secret"), CancellationToken.None);
        var previous = diagnostics.ReportPath;

        await session.RunAsync(["--bad"], (_, _) => Task.FromResult(0), CancellationToken.None);

        Assert.NotEqual(previous, diagnostics.ReportPath);
        var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
        Assert.Contains("Stage: Arguments", report);
        Assert.Contains("Clients: not selected", report);
        Assert.DoesNotContain("PermissionDenied", report);
    }

    [Fact]
    public void Report_UsesOnlySafeMetadata_RedactsKnownSecretsAndEndpointCredentials()
    {
        const string key = "sk-clb-key";
        var diagnostics = new InvocationDiagnostics(console, root);
        diagnostics.Begin(new CommandOptions(InstallerCommand.Install, new Uri("https://user:password@example.test/backend-api/codex?query-secret#fragment-secret"), null, null, null, false));
        diagnostics.RegisterSecret(key);
        diagnostics.SetStage(DiagnosticStage.ConfigWrite, Path.Combine(root, key, "config.toml"));
        var error = CaptureFailure(key + " UNRELATED_CONFIG_SENTINEL");
        error.Data["config"] = "EXCEPTION_DATA_SENTINEL";
        error.HelpLink = "https://HELP_LINK_SENTINEL";

        diagnostics.Report(new InvalidOperationException("WRAPPER_SENTINEL", error));

        var path = Assert.IsType<string>(diagnostics.ReportPath);
        var report = File.ReadAllText(path);
        Assert.Contains("UTC:", report);
        Assert.Contains("App version:", report);
        Assert.Contains("OS:", report);
        Assert.Contains("Runtime:", report);
        Assert.Contains("Clients: codex", report);
        Assert.Contains("Endpoint: https://example.test/v1/", report);
        Assert.Contains("Stage: ConfigWrite", report);
        Assert.Contains("Code: PermissionDenied", report);
        Assert.Contains(nameof(CaptureFailure), report);
        Assert.Contains("InvocationDiagnosticsTests.cs:", report);
        Assert.Contains("[REDACTED]", report);
        foreach (var secret in new[] { key, "UNRELATED_CONFIG_SENTINEL", "EXCEPTION_DATA_SENTINEL", "HELP_LINK_SENTINEL", "WRAPPER_SENTINEL", "password", "query-secret", "fragment-secret" })
        {
            Assert.DoesNotContain(secret, report + console);
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path) ?? root));
        }
    }

    [Fact]
    public void Report_DeduplicatesCauseAcrossCatchLayers_NewInvocationGetsNewFile()
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        var options = CommandLineParser.Parse([]);
        diagnostics.Begin(options);
        var original = CaptureFailure("secret");
        diagnostics.Report(original);
        var firstPath = Assert.IsType<string>(diagnostics.ReportPath);
        var originalReport = File.ReadAllText(firstPath);
        var originalConsole = console.ToString();

        diagnostics.Report(new InvalidOperationException("hidden", new Exception("hidden", original)));
        diagnostics.Report(original);

        Assert.Equal(originalReport, File.ReadAllText(firstPath));
        Assert.Equal(originalConsole, console.ToString());
        diagnostics.Begin(options);
        diagnostics.Report(original);
        Assert.NotEqual(firstPath, diagnostics.ReportPath);
        Assert.Equal(2, Directory.GetFiles(root, "diagnostic.txt", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void AggregateWithRecordedCause_RecordsNewCauseWithoutRepeatingOriginal()
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        var original = CaptureFailure("ORIGINAL_SECRET");
        diagnostics.Report(original);

        diagnostics.Report(new AggregateException("WRAPPER_SECRET", original, new TimeoutException("NEW_SECRET")));

        var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
        Assert.Equal(1, report.Split("Type: System.UnauthorizedAccessException").Length - 1);
        Assert.Equal(1, report.Split("Type: System.TimeoutException").Length - 1);
        Assert.Contains("TimeoutOrCancellation", report);
        Assert.DoesNotContain("ORIGINAL_SECRET", report + console);
        Assert.DoesNotContain("WRAPPER_SECRET", report + console);
        Assert.DoesNotContain("NEW_SECRET", report + console);
    }

    [Fact]
    public async Task ReportWriteFailure_PreservesOriginalSafeReasonAndPause()
    {
        Directory.CreateDirectory(root);
        var blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "WRITE_FAILURE_SENTINEL");
        var diagnostics = new InvocationDiagnostics(console, blocked);
        var reads = 0;
        var session = new ConsoleSession(false, false, () => { reads++; return string.Empty; }, new StringWriter(), console, diagnostics);

        var result = await session.RunAsync([], (_, _) => throw CaptureFailure("ORIGINAL_SECRET"), CancellationToken.None);

        Assert.Equal(ExitCodes.UnexpectedFailure, result);
        Assert.Equal(1, reads);
        Assert.Null(diagnostics.ReportPath);
        Assert.Contains("Диагностический файл недоступен", console.ToString());
        Assert.Contains("Code: PermissionDenied", console.ToString());
        Assert.Contains("UnauthorizedAccessException", console.ToString());
        Assert.DoesNotContain("ORIGINAL_SECRET", console.ToString());
        Assert.DoesNotContain("WRITE_FAILURE_SENTINEL", console.ToString());
    }

    [Fact]
    public async Task ParseFailure_ReportsWithoutArgumentContent()
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        var session = new ConsoleSession(true, true, () => null, new StringWriter(), console, diagnostics);

        var result = await session.RunAsync(["--ARGUMENT_SECRET"], (_, _) => throw new InvalidOperationException("must not run"), CancellationToken.None);

        Assert.Equal(ExitCodes.InvalidArguments, result);
        var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
        Assert.Contains("Stage: Arguments", report);
        Assert.Contains("Code: InvalidArguments", report);
        Assert.DoesNotContain("ARGUMENT_SECRET", report + console);
    }

    [Fact]
    public async Task UnexpectedArgumentException_IsNotMisclassifiedAsParseFailure()
    {
        var diagnostics = new InvocationDiagnostics(console, root);
        var session = new ConsoleSession(true, true, () => null, new StringWriter(), console, diagnostics);

        var result = await session.RunAsync([], (_, _) => throw new ArgumentException("UNKNOWN_SECRET"), CancellationToken.None);

        Assert.Equal(ExitCodes.UnexpectedFailure, result);
        var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
        Assert.Contains("Code: Unknown", report);
        Assert.DoesNotContain("UNKNOWN_SECRET", report + console);
        Assert.DoesNotContain("Code: InvalidArguments", report);
    }

    private static Exception CaptureFailure(string message)
    {
        try
        {
            throw new UnauthorizedAccessException(message);
        }
        catch (Exception error)
        {
            return error;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}
