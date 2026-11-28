using System.Text.Json;

namespace OpencodeEtProxy.CodexLb;

public static class ProviderConnectionSettings
{
    public static string? ReadBaseUrl(string directory)
    {
        try
        {
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "connection.json")));
            if (settings.RootElement.ValueKind == JsonValueKind.Object &&
                settings.RootElement.TryGetProperty("baseUrl", out var baseUrl) &&
                baseUrl.ValueKind == JsonValueKind.String &&
                baseUrl.GetString() is { Length: > 0 } value)
            {
                return new CodexLbConnection(value).BaseUri.AbsoluteUri.TrimEnd('/');
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Without a usable preset, the server address can still be entered manually.
        }

        return null;
    }
}
