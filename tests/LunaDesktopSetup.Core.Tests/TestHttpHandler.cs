using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace LunaDesktopSetup.Core.Tests;

internal sealed class TestHttpHandler : HttpMessageHandler
{
    public TestHttpHandler(HttpStatusCode statusCode)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode StatusCode { get; set; }
    public string UsageResponse { get; set; } = """{"limits":[]}""";
    public bool ScopedUsage { get; set; }
    public string NativeResponse { get; set; } = "{}";
    public HttpStatusCode NativeStatus { get; set; } = HttpStatusCode.OK;
    public HttpStatusCode CatalogStatusCode { get; set; } = HttpStatusCode.OK;
    public string CatalogResponse { get; set; } = """{"models":[{"slug":"gpt-6.3-astra","visibility":"list","supported_in_api":true}]}""";

    public ConcurrentQueue<Uri> Requests { get; } = new();

    public ConcurrentQueue<string?> Keys { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.RequestUri ?? throw new InvalidOperationException("Не указан адрес проверки.");
        Requests.Enqueue(uri);
        Keys.Enqueue(request.Headers.Authorization?.Parameter);
        var catalog = uri.AbsolutePath.EndsWith("/backend-api/codex/models", StringComparison.Ordinal);
        var native = uri.AbsolutePath.EndsWith("/v1/usage/me", StringComparison.Ordinal);
        var response = new HttpResponseMessage(catalog ? CatalogStatusCode : native ? NativeStatus : StatusCode)
        {
            Content = new StringContent(catalog ? CatalogResponse : native ? NativeResponse : UsageResponse, Encoding.UTF8, "application/json")
        };
        if (ScopedUsage && !native && !catalog)
        {
            response.Headers.Add("X-Codex-LB-Desktop-Usage", "scoped-v1");
        }
        return Task.FromResult(response);
    }
}
