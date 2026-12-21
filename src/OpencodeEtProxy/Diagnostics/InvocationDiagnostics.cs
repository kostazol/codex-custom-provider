using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OpencodeEtProxy.Cli;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Storage;
using OpencodeEtProxy.Codex;

namespace OpencodeEtProxy.Diagnostics;

public sealed class InvocationDiagnostics(TextWriter? output = null, string? directory = null)
{
    private static readonly ConditionalWeakTable<Exception, DiagnosticDetail> Details = new();
    private static readonly ConditionalWeakTable<Exception, string[]> OwnedFields = new();
    private readonly HashSet<Exception> recorded = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> secrets = new(StringComparer.Ordinal);
    private readonly StringBuilder events = new();
    private string clients = "not selected";
    private string endpoint = "not selected";
    private string? contextPath;
    private DateTimeOffset started = DateTimeOffset.UtcNow;
    public DiagnosticStage Stage { get; private set; } = DiagnosticStage.Arguments;
    public string? ReportPath { get; private set; }
    public bool HasErrors => recorded.Count > 0;

    public void Begin()
    {
        recorded.Clear();
        secrets.Clear();
        events.Clear();
        ReportPath = null;
        started = DateTimeOffset.UtcNow;
        clients = "not selected";
        endpoint = "not selected";
        RegisterSecret(Environment.GetEnvironmentVariable("CODEXLB_API_KEY"));
        SetStage(DiagnosticStage.Arguments);
    }

    public void Begin(CommandOptions options)
    {
        Begin();
        clients = "codex";
        if (options.BaseUri is not null)
        {
            endpoint = CanonicalEndpoint(options.BaseUri);
        }

        SetStage(DiagnosticStage.ResolvePaths);
    }

    public void RegisterSecret(string? secret)
    {
        if (!string.IsNullOrEmpty(secret))
        {
            secrets.Add(secret);
        }
    }

    public void SetStage(DiagnosticStage stage, string? path = null)
    {
        Stage = stage;
        contextPath = path;
    }

    public static T WithCode<T>(T error, DiagnosticCode code, long? line = null, long? column = null) where T : Exception
    {
        Details.GetValue(error, _ => new DiagnosticDetail(code, line, column));
        return error;
    }

    internal static T WithOwnedFields<T>(T error, IEnumerable<string> fields) where T : Exception
    {
        string[] allowed = ["model", "model_provider", "model_reasoning_effort", "CODEXLB_API_KEY", .. new[] { "name", "base_url", "model_catalog_url", "wire_api", "env_key", "supports_websockets", "requires_openai_auth" }.Select(key => "model_providers.codex-lb." + key)];
        OwnedFields.Add(error, fields.Where(field => allowed.Contains(field, StringComparer.Ordinal)).ToArray());
        return WithCode(error, DiagnosticCode.UninstallConflict);
    }

    public void Report(Exception error)
    {
        var causes = GetCauses(error);
        var pending = causes.Where(cause => !recorded.Contains(cause)).ToArray();
        var duplicateWrapper = causes.Any(recorded.Contains) && pending.All(cause => cause.InnerException is not null);
        recorded.UnionWith(causes);
        if (pending.Length == 0 || duplicateWrapper)
        {
            return;
        }

        var entry = new StringBuilder();
        var summaries = new List<string>();
        entry.AppendLine($"Stage: {Stage}");
        if (contextPath is not null)
        {
            entry.AppendLine($"Config path: {SanitizePath(contextPath)}");
        }

        foreach (var cause in pending)
        {
            entry.AppendLine($"Type: {cause.GetType().FullName}");
            entry.AppendLine(Describe(cause));
            summaries.Add($"{cause.GetType().Name}. {Describe(cause)}");
            var frames = new StackTrace(cause, true).GetFrames();
            if (frames.Length == 0 && ReferenceEquals(cause, error))
            {
                frames = new StackTrace(1, true).GetFrames();
            }

            foreach (var frame in frames.Take(64))
            {
                var method = frame.GetMethod();
                entry.AppendLine($"  at {method?.DeclaringType?.FullName}.{method?.Name} ({Path.GetFileName(frame.GetFileName())}:{frame.GetFileLineNumber()})");
            }
        }

        events.Append(entry);
        var console = output ?? Console.Error;
        console.WriteLine(error is CodexProcessException processError ? processError.Message : Clean($"Операция не завершена. Этап: {Stage}. Тип: {error.GetType().Name}. {Describe(error)}"));
        foreach (var summary in summaries.Skip(1))
        {
            console.WriteLine(Clean($"Причина: {summary}"));
        }

        if (contextPath is not null)
        {
            console.WriteLine(Clean($"Config: {SanitizePath(contextPath)}"));
        }

        var report = Clean($"UTC: {started:O}\nApp version: {Assembly.GetExecutingAssembly().GetName().Version}\nOS: {RuntimeInformation.OSDescription}\nRuntime: {RuntimeInformation.FrameworkDescription}\nClients: {clients}\nEndpoint: {endpoint}\n{events}");
        try
        {
            var path = ReportPath ?? CreateReport();
            new AtomicFileWriter().Write(path, Encoding.UTF8.GetBytes(report), true);
            ReportPath = path;
            if (error is not CodexProcessException { Running: true })
            {
                console.WriteLine(Clean($"Диагностика: {ReportPath}. Отправьте этот файл агенту."));
            }
        }
        catch (Exception writeError)
        {
            if (error is CodexProcessException)
            {
                console.WriteLine($"Диагностический файл недоступен ({writeError.GetType().Name}). Stage: {Stage}. {Describe(error)} Проверьте доступ к OS temp.");
                return;
            }

            console.WriteLine($"Диагностический файл недоступен ({writeError.GetType().Name}); исходная ошибка сохранена ниже. Проверьте права и свободное место OS temp.");
            console.WriteLine(report);
        }
    }

    private string CreateReport()
    {
        var root = directory ?? Path.Combine(Path.GetTempPath(), "OpencodeEtProxy-diagnostics");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(root);
        }
        else
        {
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException();
        }

        new SecureStorage().EnsureProtectedDirectory(root);
        var runDirectory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            new SecureStorage().EnsureProtectedDirectory(runDirectory);
        }
        else
        {
            Directory.CreateDirectory(runDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return Path.Combine(runDirectory, "diagnostic.txt");
    }

    private static IReadOnlyList<Exception> GetCauses(Exception error)
    {
        var pending = new Queue<Exception>();
        var result = new List<Exception>();
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        pending.Enqueue(error);
        while (pending.Count > 0 && result.Count < 16)
        {
            var cause = pending.Dequeue();
            if (!visited.Add(cause))
            {
                continue;
            }

            result.Add(cause);
            if (cause is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions.Take(16))
                {
                    pending.Enqueue(inner);
                }
            }
            else if (cause.InnerException is { } inner)
            {
                pending.Enqueue(inner);
            }
        }

        return result;
    }

    private string Clean(string value)
    {
        foreach (var secret in secrets.OrderByDescending(value => value.Length))
        {
            value = SecretRedactor.Redact(value, secret);
            value = SecretRedactor.Redact(value, Uri.EscapeDataString(secret));
            value = SecretRedactor.Redact(value, JsonSerializer.Serialize(secret)[1..^1]);
        }

        return string.Concat(value.Select(character => char.IsControl(character) && character is not '\n' and not '\r' and not '\t' ? '?' : character));
    }

    private static string CanonicalEndpoint(Uri uri)
    {
        try
        {
            var clean = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty, Query = string.Empty, Fragment = string.Empty };
            return new CodexLbConnection(clean.Uri.AbsoluteUri).OpenAiBaseUri.AbsoluteUri;
        }
        catch (Exception)
        {
            return "invalid endpoint";
        }
    }

    public string SanitizePath(string path)
    {
        return string.Concat(Clean(path).Select(character => char.IsControl(character) ? '?' : character));
    }

    private string Describe(Exception error)
    {
        if (error is CodexProcessException processError)
        {
            return $"Code: {(processError.Running ? "CodexRunning" : "CodexProcessCheckFailed")}. {processError.Message}";
        }

        if (error is CodexPluginCommandException pluginError)
        {
            return $"Code: CodexPluginCommandFailed. codex plugin {pluginError.Command}: {string.Join("; ", pluginError.Attempts)}. Проверьте версию Codex и права на папку плагинов; исходный вывод CLI скрыт.";
        }

        if (error is CodexHookException hookError)
        {
            return hookError.Failure == CodexHookFailure.Disabled
                ? "Code: CodexHookDisabled. Codex загрузил хук codex-lb-limits, но он отключён. Проверьте состояние плагина в Codex."
                : "Code: CodexHookNotLoaded. Codex CLI установил плагин, но App Server не показал его хук. Проверьте, что Desktop и CLI используют один CODEX_HOME и что плагин включён.";
        }

        if (OwnedFields.TryGetValue(error, out var fields))
        {
            return $"Code: {DiagnosticCode.UninstallConflict}. Owned fields: {string.Join(", ", fields)}. User values preserved; recovery state retained for retry.";
        }

        if (Details.TryGetValue(error, out var detail))
        {
            var reason = detail.Code switch
            {
                DiagnosticCode.InvalidArguments => "Ошибка: некорректные аргументы. Проверьте параметры по --help; значения аргументов скрыты.",
                DiagnosticCode.TomlSyntax => "Некорректный TOML. Исправьте синтаксис в указанной позиции; содержимое скрыто.",
                DiagnosticCode.JsonSyntax => "Некорректный JSON/JSONC. Исправьте синтаксис; содержимое скрыто.",
                DiagnosticCode.MissingModel => "Выбранная модель отсутствует в /v1/models. Проверьте --model и доступ модели для ключа.",
                DiagnosticCode.ModelsShape => "Ответ /v1/models должен содержать data array с непустыми строковыми id. Проверьте endpoint и совместимость API.",
                DiagnosticCode.UsageUnsupported => "Сервер не поддерживает GET /v1/usage (HTTP 404/405). Проверьте адрес и версию codex-lb. Остаток неизвестен.",
                DiagnosticCode.UsageShape => "Некорректный ответ GET /v1/usage. Проверьте совместимость codex-lb. Остаток неизвестен; содержимое ответа скрыто.",
                DiagnosticCode.InvalidCredential => "Некорректный API key. Введите непустой ключ без пробелов и управляющих символов.",
                DiagnosticCode.InteractiveCredentialRequired => "Для non-interactive установки задайте CODEXLB_API_KEY.",
                DiagnosticCode.CodexConfiguration => "Не удалось настроить Codex. Проверьте указанную ниже причину; recovery backups сохранены при сбое отката.",
                DiagnosticCode.ConfigurationMismatch => "Настройки отсутствуют или не соответствуют запросу. Выполните repair; проверьте config и наличие credential.",
                DiagnosticCode.UninstallConflict => "Файлы изменены после установки или recovery state недоступен. Сохраните пользовательские изменения; проверьте backups.",
                _ => "Неизвестная ошибка; отправьте диагностический файл агенту."
            };
            return $"Code: {detail.Code}. {reason}" + (detail.Line is null ? string.Empty : $" Line: {detail.Line}; column: {detail.Column} (1-based).");
        }

        return error switch
        {
            HttpRequestException { StatusCode: { } status } => $"Code: HttpStatus. HTTP {(int)status}. " + ((int)status == 401 ? "Проверьте API key и endpoint; ключ отклонён." : (int)status == 403 ? "Проверьте права доступа API key." : (int)status == 429 ? "Превышен лимит; повторите позже." : Stage == DiagnosticStage.UsageEndpoint ? "Проверьте доступность /v1/usage и настройки сервера." : "Проверьте доступность /v1/models и настройки сервера."),
            HttpRequestException => "Code: HttpTransport. Проверьте сеть, DNS, TLS и доступность endpoint.",
            JsonException json => $"Code: JsonSyntax. Некорректный JSON; содержимое скрыто. Line: {json.LineNumber + 1}; byte column: {json.BytePositionInLine + 1} (1-based).",
            UnauthorizedAccessException => "Code: PermissionDenied. Проверьте права доступа к указанному пути; не запускайте installer с повышенными правами без необходимости.",
            IOException => "Code: FileSystem. Проверьте доступность пути, блокировки, права и свободное место.",
            TimeoutException or OperationCanceledException => "Code: TimeoutOrCancellation. Операция отменена или превышено время ожидания; проверьте сеть и повторите.",
            FormatException or InvalidDataException => "Code: ConfigurationFormat. Проверьте синтаксис и структуру config; исходное сообщение скрыто.",
            _ => "Code: Unknown. Сообщение скрыто для защиты секретов. Отправьте диагностический файл агенту."
        };
    }
}
