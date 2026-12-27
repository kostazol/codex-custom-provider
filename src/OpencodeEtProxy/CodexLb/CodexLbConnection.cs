namespace OpencodeEtProxy.CodexLb;

public sealed class CodexLbConnection
{
    public CodexLbConnection(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || value.Contains('\\') || value.Contains('@') || value.Contains('%') || value.Split('/').Any(segment => segment is "." or "..") || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || value.Contains('?') || value.Contains('#'))
        {
            throw new ArgumentException("Некорректный URL: credentials, query и fragment запрещены.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            throw new ArgumentException("Разрешён HTTPS или HTTP для localhost.");
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var endpointCount = 0;
        for (var index = 0; index < segments.Length; index++)
        {
            if (segments[index].Equals("v1", StringComparison.OrdinalIgnoreCase) || segments[index].Equals("backend-api", StringComparison.OrdinalIgnoreCase))
            {
                endpointCount++;
            }
        }

        var suffix = path.EndsWith("/backend-api/codex", StringComparison.OrdinalIgnoreCase) ? "/backend-api/codex" : path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/v1" : string.Empty;
        if (endpointCount > 1 || (endpointCount == 1 && suffix.Length == 0) || path.Contains("//", StringComparison.Ordinal) || path.Contains('%'))
        {
            throw new ArgumentException("Некорректный URL: смешанные или повторные endpoints запрещены.");
        }

        path = suffix.Length == 0 ? path : path[..^suffix.Length];
        BaseUri = new UriBuilder(uri) { Path = path + "/" }.Uri;
        OpenAiBaseUri = new UriBuilder(uri) { Path = path + "/v1/" }.Uri;
        CodexBaseUri = new UriBuilder(uri) { Path = path + "/backend-api/codex" }.Uri;
    }

    public Uri BaseUri { get; }
    public Uri OpenAiBaseUri { get; }
    public Uri CodexBaseUri { get; }
    public Uri NativeUsageUri => new(OpenAiBaseUri, "usage/me?display=percent");
    public Uri MonthlyUsageUri => new(OpenAiBaseUri, "usage/me");
    public Uri CodexModelsUri => GetCodexModelsUri(CodexBaseUri);

    internal static Uri GetCodexModelsUri(Uri codexBaseUri) => new(codexBaseUri.AbsoluteUri.TrimEnd('/') + "/models");
}
