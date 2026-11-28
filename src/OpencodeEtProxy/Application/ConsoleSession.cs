using OpencodeEtProxy.Cli;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Application;

public sealed class ConsoleSession(bool inputRedirected, bool outputRedirected, Func<string?> readLine, TextWriter output, TextWriter error, InvocationDiagnostics? diagnostics = null)
{
    private readonly InvocationDiagnostics diagnostics = diagnostics ?? new InvocationDiagnostics(error);

    public static ConsoleSession CreateDefault(InvocationDiagnostics? diagnostics = null)
    {
        return new ConsoleSession(Console.IsInputRedirected, Console.IsOutputRedirected, Console.ReadLine, Console.Out, Console.Error, diagnostics);
    }

    public async Task<int> RunAsync(string[] args, Func<CommandOptions, CancellationToken, Task<int>> run, CancellationToken cancellationToken)
    {
        var exitCode = ExitCodes.UnexpectedFailure;
        var help = false;
        var parsing = true;
        try
        {
            diagnostics.Begin();
            var options = CommandLineParser.Parse(args, ProviderConnectionSettings.ReadBaseUrl(AppContext.BaseDirectory));
            parsing = false;
            diagnostics.Begin(options);
            help = options.Command == InstallerCommand.Help;
            exitCode = await run(options, cancellationToken);
        }
        catch (ArgumentException exception) when (parsing)
        {
            diagnostics.Report(InvocationDiagnostics.WithCode(exception, DiagnosticCode.InvalidArguments));
            error.WriteLine(CommandLineParser.HelpText);
            exitCode = ExitCodes.InvalidArguments;
        }
        catch (OperationCanceledException exception)
        {
            diagnostics.Report(exception);
        }
        catch (Exception exception)
        {
            diagnostics.Report(exception);
        }

        if (!inputRedirected && !outputRedirected && !help && (args.Length == 0 || exitCode != ExitCodes.Success))
        {
            try
            {
                output.WriteLine("Нажмите Enter для выхода.");
                _ = readLine();
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        return exitCode;
    }

    public string ReadApiKey()
    {
        if (inputRedirected || outputRedirected)
        {
            throw InvocationDiagnostics.WithCode(new InvalidOperationException("Для non-interactive установки задайте CODEXLB_API_KEY."), DiagnosticCode.InteractiveCredentialRequired);
        }

        output.WriteLine("Внимание: API key будет виден при вводе.");
        output.Write("codex-lb API key: ");
        return readLine() ?? throw new InvalidOperationException("Ввод отменён.");
    }
}
