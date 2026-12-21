using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.CodexLb;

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
            return await JsonSerializer.DeserializeAsync<CodexLbUsage>(stream, UsageFormatter.JsonOptions, cancellationToken) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw InvocationDiagnostics.WithCode(new HttpRequestException("Invalid usage response."), DiagnosticCode.UsageShape);
        }
    }
}
