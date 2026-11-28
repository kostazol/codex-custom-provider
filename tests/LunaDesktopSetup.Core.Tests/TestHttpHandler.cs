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

    public ConcurrentQueue<Uri> Requests { get; } = new();

    public ConcurrentQueue<string?> Keys { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Enqueue(request.RequestUri ?? throw new InvalidOperationException("Не указан адрес проверки."));
        Keys.Enqueue(request.Headers.Authorization?.Parameter);
        return Task.FromResult(new HttpResponseMessage(StatusCode)
        {
            Content = new StringContent("{\"limits\":[]}", Encoding.UTF8, "application/json")
        });
    }
}
