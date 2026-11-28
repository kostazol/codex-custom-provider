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
