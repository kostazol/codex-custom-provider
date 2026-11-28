using System.Text.Json;
using System.Text.RegularExpressions;
using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy;

public sealed class LunaUsageReader
{
    private readonly CodexLbClient codexLbClient;
    private readonly string pluginRoot;
    private readonly Func<string, string?> environmentReader;

    public LunaUsageReader(CodexLbClient codexLbClient, string pluginRoot, Func<string, string?> environmentReader)
    {
        this.codexLbClient = codexLbClient;
        this.pluginRoot = pluginRoot;
        this.environmentReader = environmentReader;
    }

    public Task<JsonElement> ReadAsync(CancellationToken cancellationToken)
    {
        return ReadAsync(null, cancellationToken);
    }

    public async Task<JsonElement> ReadAsync(string? fallbackBaseUrl, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var home = environmentReader("CUSTOM_PROVIDER_LIMITS_CODEX_HOME") ?? environmentReader("LUNA_CODEX_HOME");
            var ignoreInheritedKey = false;
            if (string.IsNullOrEmpty(home) && environmentReader("LOCALAPPDATA") is { Length: > 0 } local)
            {
                var privateHome = Path.Combine(local, "OpencodeEtProxy", "LunaLimits", "codex-home");
                if (File.Exists(Path.Combine(privateHome, "config.toml")) && File.Exists(Path.Combine(privateHome, ".env")))
                {
                    home = privateHome;
                    ignoreInheritedKey = true;
                }
            }

            if (!string.IsNullOrEmpty(home) && !Path.IsPathFullyQualified(home))
            {
                return Unavailable("Не удалось прочитать настройки провайдера. Укажите полный путь к папке настроек.");
            }

            var baseUrl = environmentReader("CUSTOM_PROVIDER_LIMITS_BASE_URL") ?? environmentReader("LUNA_BASE_URL");
            if (string.IsNullOrEmpty(baseUrl))
            {
                baseUrl = null;
                if (!string.IsNullOrEmpty(home) && File.Exists(Path.Combine(home, "config.toml")))
                {
                    var profile = await File.ReadAllTextAsync(Path.Combine(home, "config.toml"), cancellationToken);
                    var match = Regex.Match(profile, "^# Managed by (?:Custom Provider Limits|Luna Limits)\\.\\r?\\n\\[model_providers\\.codex-lb\\]\\r?\\nbase_url = (\"[^\\r\\n]+\")\\r?\\n?$", RegexOptions.CultureInvariant);
                    if (match.Success)
                    {
                        baseUrl = JsonSerializer.Deserialize<string>(match.Groups[1].Value);
                    }
                }

                baseUrl ??= fallbackBaseUrl ?? ProviderConnectionSettings.ReadBaseUrl(pluginRoot) ??
                    CodexCredentialResolver.ReadSavedEndpoint(home ?? environmentReader("CODEX_HOME"))?.AbsoluteUri;
            }

            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                return Unavailable("Укажите адрес сервера в настройках пользовательского провайдера и обновите лимиты.");
            }

            var endpoint = new CodexLbConnection(baseUrl).OpenAiBaseUri;
            var apiKey = ignoreInheritedKey ? null : environmentReader("CODEXLB_API_KEY");
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                apiKey = CodexCredentialResolver.ReadSavedKey(home ?? environmentReader("CODEX_HOME"), endpoint);
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return Unavailable("Не удалось прочитать настройки подключения. Повторите настройку провайдера с вашим ключом и обновите лимиты.");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var usage = await codexLbClient.GetUsageAsync(endpoint, apiKey, timeout.Token);
            return JsonSerializer.SerializeToElement(LunaUsageSnapshot.Create(usage, apiKey), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable("Сервер не ответил вовремя. Повторите попытку.");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable("Не удалось получить лимиты пользовательского провайдера. Повторите попытку позже.");
        }
    }

    private static JsonElement Unavailable(string message)
    {
        return JsonSerializer.SerializeToElement(new { status = "unavailable", message });
    }
}
