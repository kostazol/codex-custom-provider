using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.CodexLb;

public sealed record NativeUsage(string Source, string Window, decimal? RemainingPercent);

public sealed class CodexLbClient
{
    private readonly HttpClient httpClient;

    public CodexLbClient(HttpClient httpClient)
    {
        this.httpClient = httpClient;
    }

    public async Task<IReadOnlyList<CodexLbModel>> GetModelsAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "models"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Model endpoint returned an unsuccessful HTTP status.", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException error)
        {
            throw InvocationDiagnostics.WithCode(new InvalidDataException("Invalid models JSON.", error), DiagnosticCode.ModelsShape);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                throw InvocationDiagnostics.WithCode(new InvalidDataException("Ответ /v1/models не содержит data array."), DiagnosticCode.ModelsShape);
            }

            var models = new List<CodexLbModel>();
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String || idElement.GetString() is not { Length: > 0 } id)
                {
                    throw InvocationDiagnostics.WithCode(new InvalidDataException("Invalid model id."), DiagnosticCode.ModelsShape);
                }

                models.Add(new CodexLbModel(id));
            }

            return models;
        }
    }

    public async Task<IReadOnlySet<string>> GetVisibleCodexModelsAsync(CodexLbConnection connection, string apiKey, CancellationToken cancellationToken)
    {
        var catalogUri = connection.CodexModelsUri;
        using var request = new HttpRequestMessage(HttpMethod.Get, catalogUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri is { } responseUri && responseUri != catalogUri)
        {
            throw new HttpRequestException("Codex catalog endpoint returned an unsuccessful status or redirected the request.", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Invalid Codex model catalog.");
        }

        var visible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in models.EnumerateArray())
        {
            if (model.ValueKind != JsonValueKind.Object ||
                !model.TryGetProperty("slug", out var slug) || slug.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(slug.GetString()) ||
                !model.TryGetProperty("visibility", out var visibility) || visibility.ValueKind != JsonValueKind.String ||
                !model.TryGetProperty("supported_in_api", out var supported) || supported.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new InvalidDataException("Invalid Codex model catalog entry.");
            }

            if (visibility.GetString() == "list" && supported.GetBoolean())
            {
                visible.Add(slug.GetString()!);
            }
        }

        return visible;
    }

    public async Task<NativeUsage?> ReadNativeUsageAsync(CodexLbConnection connection, string apiKey, CodexLbUsage usage, CancellationToken cancellationToken)
    {
        if (!usage.SupportsScopedUsage && usage.Limits?.Count(rule => rule is { Source: "api_key_limit", LimitType: "cost_usd", LimitWindow: "monthly", ModelFilter: null }) != 1)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, connection.NativeUsageUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri is { } uri && uri != connection.NativeUsageUri)
            {
                return null;
            }

            await response.Content.LoadIntoBufferAsync(64 * 1024, timeout.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("reached", out var reached) ||
                reached.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("usage_periods", out var periods) || periods.ValueKind != JsonValueKind.Array ||
                periods.GetArrayLength() != 1 || !IsMonthlyBudget(periods[0]))
            {
                return null;
            }

            if (!root.TryGetProperty("quota", out var quota))
            {
                return new NativeUsage("api_key", "monthly", null);
            }

            return quota.ValueKind == JsonValueKind.Object &&
                quota.TryGetProperty("display_scale", out var scale) && scale.ValueKind == JsonValueKind.String && scale.ValueEquals("percent") &&
                quota.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String && source.GetString() is "api_key" or "account" or "pool" &&
                quota.TryGetProperty("limit_window", out var window) && window.ValueKind == JsonValueKind.String && window.GetString() is "5h" or "daily" or "weekly" or "7d" or "monthly" &&
                quota.TryGetProperty("remaining_percent", out var left) && left.ValueKind == JsonValueKind.Number && left.TryGetDecimal(out var percent) && percent is >= 0 and <= 100
                ? new NativeUsage(source.GetString()!, window.GetString()!, percent)
                : null;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException ||
            error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static bool IsMonthlyBudget(JsonElement period)
    {
        return period.ValueKind == JsonValueKind.Object &&
            period.TryGetProperty("period", out var unit) && unit.ValueKind == JsonValueKind.String && unit.ValueEquals("month") &&
            period.TryGetProperty("period_start", out var start) && start.ValueKind == JsonValueKind.Number && start.TryGetInt64(out var from) &&
            period.TryGetProperty("period_end", out var end) && end.ValueKind == JsonValueKind.Number && end.TryGetInt64(out var to) && to > from &&
            IsDollarAmount("current_usage_amount") && IsDollarAmount("effective_usage_limit");

        bool IsDollarAmount(string name) =>
            period.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("unit", out var currency) && currency.ValueKind == JsonValueKind.String && currency.ValueEquals("usd") &&
            value.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.String &&
            System.Text.RegularExpressions.Regex.IsMatch(amount.GetString()!, @"\A[0-9]{1,19}\.[0-9]{2,9}\z");
    }

    public async Task<CodexLbUsage> GetUsageAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Any(char.IsWhiteSpace) || apiKey.Any(char.IsControl))
        {
            throw InvocationDiagnostics.WithCode(new InvalidDataException("Invalid API key."), DiagnosticCode.InvalidCredential);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new CodexLbConnection(baseUri.ToString()).OpenAiBaseUri, "usage"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            throw InvocationDiagnostics.WithCode(new HttpRequestException("Usage endpoint unsupported.", null, response.StatusCode), DiagnosticCode.UsageUnsupported);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Usage endpoint returned an unsuccessful HTTP status.", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            var usage = await JsonSerializer.DeserializeAsync<CodexLbUsage>(stream, UsageFormatter.JsonOptions, cancellationToken) ?? throw new JsonException();
            return usage with
            {
                SupportsScopedUsage = response.Headers.TryGetValues("X-Codex-LB-Desktop-Usage", out var values) && values.Contains("scoped-v1")
            };
        }
        catch (JsonException)
        {
            throw InvocationDiagnostics.WithCode(new HttpRequestException("Invalid usage response."), DiagnosticCode.UsageShape);
        }
    }
}
