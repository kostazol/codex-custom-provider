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
        return Task.FromResult(new HttpResponseMessage(catalog ? CatalogStatusCode : StatusCode)
        {
            Content = new StringContent(catalog ? CatalogResponse : "{\"limits\":[]}", Encoding.UTF8, "application/json")
        });
    }
}
