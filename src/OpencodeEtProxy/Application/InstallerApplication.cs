using System.Text.Json;
using OpencodeEtProxy.Cli;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Diagnostics;
using OpencodeEtProxy.Storage;

namespace OpencodeEtProxy.Application;

public sealed class InstallerApplication
{
    private readonly CodexLbClient codexLbClient;
    private readonly Func<string> keyPrompt;
    private readonly InvocationDiagnostics diagnostics;
    private readonly ICodexProcessChecker codexProcessChecker;
    private readonly ICodexPluginInstaller codexPluginInstaller;

    public InstallerApplication(CodexLbClient codexLbClient, Func<string> keyPrompt, InvocationDiagnostics diagnostics, ICodexProcessChecker codexProcessChecker, ICodexPluginInstaller codexPluginInstaller)
    {
        this.codexLbClient = codexLbClient;
        this.keyPrompt = keyPrompt;
        this.diagnostics = diagnostics;
        this.codexProcessChecker = codexProcessChecker;
        this.codexPluginInstaller = codexPluginInstaller;
    }

    public static InstallerApplication CreateDefault(InvocationDiagnostics? diagnostics = null)
    {
        diagnostics ??= new InvocationDiagnostics();
        var session = ConsoleSession.CreateDefault(diagnostics);
        return new InstallerApplication(new CodexLbClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }), session.ReadApiKey, diagnostics, new CodexProcessChecker(), new CodexPluginInstaller());
    }

    public async Task<int> RunAsync(CommandOptions options, CancellationToken cancellationToken)
    {
        if (options.Command == InstallerCommand.Help)
        {
            Console.WriteLine(CommandLineParser.HelpText);
            return ExitCodes.Success;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var baseUri = options.BaseUri;
            if (baseUri is null && options.Command != InstallerCommand.Uninstall &&
                CodexCredentialResolver.ReadSavedEndpoint(options.CodexHome) is { } savedEndpoint)
            {
                baseUri = CommandLineParser.NormalizeBaseUri(savedEndpoint.AbsoluteUri);
                options = options with { BaseUri = baseUri };
            }

            diagnostics.Begin(options);
            if (options.Command is InstallerCommand.Install or InstallerCommand.Repair or InstallerCommand.Uninstall)
            {
                diagnostics.SetStage(DiagnosticStage.CodexPreflight);
                codexProcessChecker.EnsureStopped();
            }

            if (options.Command == InstallerCommand.Uninstall)
            {
                var codex = new CodexConfigurator(diagnostics: diagnostics, processChecker: codexProcessChecker);
                diagnostics.SetStage(DiagnosticStage.CodexPlugin);
                await codexPluginInstaller.UninstallAsync(options.CodexHome, cancellationToken);
                return codex.Uninstall(options.CodexHome) ? ExitCodes.Success : ExitCodes.ConfigurationFailure;
            }

            if (baseUri is null)
            {
                diagnostics.SetStage(DiagnosticStage.Arguments);
                diagnostics.Report(InvocationDiagnostics.WithCode(new ArgumentException("Укажите адрес сервера через --url или connection.json."), DiagnosticCode.InvalidArguments));
                return ExitCodes.InvalidArguments;
            }

            if (options.Command == InstallerCommand.Usage)
            {
                return await UsageAsync(options, baseUri, cancellationToken);
            }

            return await RunCodexCommandAsync(options, new CodexLbConnection(baseUri.AbsoluteUri), cancellationToken);
        }
        catch (CodexProcessException error)
        {
            diagnostics.SetStage(DiagnosticStage.CodexPreflight);
            diagnostics.Report(error);
            return ExitCodes.ConfigurationFailure;
        }
        catch (InvalidDataException error)
        {
            diagnostics.Report(error);
            return ExitCodes.ConfigurationFailure;
        }
        catch (HttpRequestException error)
        {
            diagnostics.Report(error);
            return ExitCodes.EndpointFailure;
        }
        catch (TimeoutException error)
        {
            diagnostics.Report(error);
            return ExitCodes.EndpointFailure;
        }
        catch (InvalidOperationException error)
        {
            diagnostics.Report(error);
            return ExitCodes.UnexpectedFailure;
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            diagnostics.Report(error);
            return ExitCodes.EndpointFailure;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            diagnostics.Report(error);
            return ExitCodes.ConfigurationFailure;
        }
    }

    private async Task<int> RunCodexCommandAsync(CommandOptions options, CodexLbConnection connection, CancellationToken cancellationToken)
    {
        var codex = new CodexConfigurator(diagnostics: diagnostics, processChecker: codexProcessChecker);
        if (options.Command is InstallerCommand.Install or InstallerCommand.Repair)
        {
            var apiKey = ResolveApiKey(options, connection.OpenAiBaseUri);
            var home = CodexConfigurator.ResolveHome(options.CodexHome);
            var configPath = Path.Combine(home, "config.toml");
            var envPath = Path.Combine(home, ".env");
            diagnostics.SetStage(DiagnosticStage.CodexPreflight, configPath);
            _ = new CodexConfigEditor().Apply(File.Exists(configPath) ? TextFileContent.Read(configPath).Text : string.Empty, connection.CodexBaseUri, options.Model, options.ReasoningEffort, !options.NoActivate);
            diagnostics.SetStage(DiagnosticStage.CodexPreflight, envPath);
            _ = new CodexEnvEditor().Apply(File.Exists(envPath) ? TextFileContent.Read(envPath).Text : string.Empty, apiKey);
            var models = await GetModelsAsync(connection.OpenAiBaseUri, apiKey, cancellationToken);
            if (options.Model is not null && !models.Any(model => model.Id == options.Model))
            {
                diagnostics.SetStage(DiagnosticStage.ModelSelection);
                diagnostics.Report(InvocationDiagnostics.WithCode(new InvalidOperationException(), DiagnosticCode.MissingModel));
                return ExitCodes.EndpointFailure;
            }

            diagnostics.SetStage(DiagnosticStage.CodexPreflight);
            codexProcessChecker.EnsureStopped();
            codex.Configure(options.CodexHome, connection.CodexBaseUri, apiKey, options.Model, options.ReasoningEffort, !options.NoActivate);
            diagnostics.SetStage(DiagnosticStage.CodexPlugin);
            await codexPluginInstaller.InstallAsync(options.CodexHome, connection.OpenAiBaseUri, cancellationToken);
            Console.WriteLine("Глобальный плагин codex-lb limits установлен в Codex.");
            Console.WriteLine("Доверие к собственному хуку лимитов подтверждено. В Desktop выберите codex-lb limits через + и отправьте сообщение с плагином, либо введите codex-lb-limits.");
            Console.WriteLine("Codex настроен.");
            return ExitCodes.Success;
        }

        if (options.Command is InstallerCommand.Status or InstallerCommand.Doctor)
        {
            var configured = codex.Status(options.CodexHome, connection.CodexBaseUri, options.Model, options.ReasoningEffort, !options.NoActivate);
            if (!configured && options.Command == InstallerCommand.Doctor)
            {
                var configPath = Path.Combine(CodexConfigurator.ResolveHome(options.CodexHome), "config.toml");
                diagnostics.SetStage(DiagnosticStage.Status, configPath);
                new CodexConfigEditor().Validate(TextFileContent.Read(configPath).Text, connection.CodexBaseUri, options.Model, options.ReasoningEffort, !options.NoActivate);
                configured = true;
            }

            if (!configured)
            {
                return ExitCodes.ConfigurationFailure;
            }

            if (options.Command == InstallerCommand.Doctor)
            {
                var models = await GetModelsAsync(connection.OpenAiBaseUri, ResolveApiKey(options, connection.OpenAiBaseUri), cancellationToken);
                if (options.Model is not null && !models.Any(model => model.Id == options.Model))
                {
                    diagnostics.SetStage(DiagnosticStage.ModelSelection);
                    diagnostics.Report(InvocationDiagnostics.WithCode(new InvalidOperationException(), DiagnosticCode.MissingModel));
                    return ExitCodes.EndpointFailure;
                }
            }

            return ExitCodes.Success;
        }

        return ExitCodes.InvalidArguments;
    }

    private string ResolveApiKey(CommandOptions options, Uri baseUri)
    {
        diagnostics.SetStage(DiagnosticStage.ResolveCredential);
        var key = Environment.GetEnvironmentVariable("CODEXLB_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            key = CodexCredentialResolver.ReadSavedKey(options.CodexHome, baseUri);
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            if (options.NoPrompt)
            {
                throw InvocationDiagnostics.WithCode(new InvalidDataException("Сохранённый API key для выбранного сервера не найден."), DiagnosticCode.InvalidCredential);
            }

            key = keyPrompt();
        }

        diagnostics.RegisterSecret(key);
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsWhiteSpace) || key.Any(char.IsControl))
        {
            throw InvocationDiagnostics.WithCode(new InvalidDataException("Некорректный API key."), DiagnosticCode.InvalidCredential);
        }

        return key;
    }

    private async Task<int> UsageAsync(CommandOptions options, Uri baseUri, CancellationToken cancellationToken)
    {
        var apiKey = ResolveApiKey(options, baseUri);
        diagnostics.SetStage(DiagnosticStage.UsageEndpoint);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var usage = await codexLbClient.GetUsageAsync(baseUri, apiKey, timeout.Token);
        var output = options.Json ? UsageFormatter.FormatJson(usage) : options.Summary ? UsageFormatter.FormatSummary(usage) : UsageFormatter.Format(usage);
        output = output.Replace(JsonSerializer.Serialize(apiKey)[1..^1], "[REDACTED]", StringComparison.Ordinal);
        Console.WriteLine(SecretRedactor.Redact(output, apiKey));
        return ExitCodes.Success;
    }

    private async Task<IReadOnlyList<CodexLbModel>> GetModelsAsync(Uri endpoint, string apiKey, CancellationToken cancellationToken)
    {
        diagnostics.RegisterSecret(apiKey);
        diagnostics.SetStage(DiagnosticStage.ModelsEndpoint);
        try
        {
            return await codexLbClient.GetModelsAsync(endpoint, apiKey, cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or JsonException)
        {
            throw InvocationDiagnostics.WithCode(new HttpRequestException("Endpoint model validation failed.", error), DiagnosticCode.ModelsShape);
        }
    }
}
