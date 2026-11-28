using System.Net;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Cli;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy.Tests.CodexLb;

public sealed class UsageClientTests
{
    [Theory]
    [InlineData("https://example.test", "https://example.test/v1/usage")]
    [InlineData("https://example.test/team/v1/", "https://example.test/team/v1/usage")]
    [InlineData("https://example.test/team/backend-api/codex", "https://example.test/team/v1/usage")]
    public async Task GetUsageAsync_ValidResponse_SendsOnlyAuthenticatedGetAndPreservesCounters(string endpoint, string expectedPath)
    {
        var calls = 0;
        using var http = new HttpClient(new FakeHttpMessageHandler(request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(expectedPath, request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer synthetic-key", request.Headers.Authorization?.ToString());
            Assert.Null(request.Content);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"request_count":12,"total_tokens":1234,"cached_input_tokens":234,"total_cost_usd":1.25,"limits":[{"limit_type":"requests","limit_window":"day","max_value":12,"current_value":12,"remaining_value":0,"model_filter":"model-a","source":"api_key_limit","reset_at":"2026-09-08T12:00:00+02:00"}],"upstream_limits":[],"account_pool_usage":{"primary":0,"secondary":42.5},"future":{"nested":true}}""") };
        }));

        var usage = await new CodexLbClient(http).GetUsageAsync(new Uri(endpoint), "synthetic-key", CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.Equal(12, usage.RequestCount);
        Assert.Equal(1234, usage.TotalTokens);
        Assert.Equal(234, usage.CachedInputTokens);
        Assert.Equal(1.25m, usage.TotalCostUsd);
        var limit = Assert.IsType<CodexLbUsageLimit>(Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<CodexLbUsageLimit?>>(usage.Limits)));
        Assert.Equal(0, limit.RemainingValue);
        Assert.Equal(12, limit.CurrentValue);
        Assert.Equal(12, limit.MaxValue);
        Assert.Equal("requests", limit.LimitType);
        Assert.Equal("day", limit.LimitWindow);
        Assert.Equal("model-a", limit.ModelFilter);
        Assert.Equal("api_key_limit", limit.Source);
        Assert.Equal(DateTimeOffset.Parse("2026-09-08T10:00:00Z"), limit.ResetAt);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<CodexLbUsageLimit?>>(usage.UpstreamLimits));
        Assert.Equal(new CodexLbAccountPoolUsage(0, 42.5m), usage.AccountPoolUsage);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"request_count\":null,\"total_tokens\":null,\"cached_input_tokens\":null,\"total_cost_usd\":null,\"limits\":null,\"upstream_limits\":null,\"account_pool_usage\":null}")]
    [InlineData("{\"future\":[null,{\"value\":true}]}")]
    public async Task GetUsageAsync_MissingNullOrUnknownFields_PreservesUnknownValues(string json)
    {
        using var http = CreateHttp(json);
        var usage = await new CodexLbClient(http).GetUsageAsync(new Uri("https://example.test"), "synthetic-key", CancellationToken.None);
        Assert.Equal(new CodexLbUsage(), usage);
        Assert.Contains("остаток неизвестен", UsageFormatter.Format(usage));
    }

    [Fact]
    public async Task GetUsageAsync_NullEntriesAndPartialObjects_AreAcceptedWithoutInventingValues()
    {
        using var http = CreateHttp("""{"limits":[null,{}, {"remaining_value":0,"unknown":true}],"upstream_limits":[null],"account_pool_usage":{"primary":null,"unknown":[]}}""");
        var usage = await new CodexLbClient(http).GetUsageAsync(new Uri("https://example.test"), "synthetic-key", CancellationToken.None);
        var limits = Assert.IsAssignableFrom<IReadOnlyList<CodexLbUsageLimit?>>(usage.Limits);
        Assert.Equal(3, limits.Count);
        Assert.Null(limits[0]);
        Assert.Equal(new CodexLbUsageLimit(), limits[1]);
        Assert.Equal(new CodexLbUsageLimit(RemainingValue: 0), limits[2]);
        Assert.Null(Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<CodexLbUsageLimit?>>(usage.UpstreamLimits)));
        Assert.Equal(new CodexLbAccountPoolUsage(), usage.AccountPoolUsage);
        Assert.Contains("primary неизвестно; secondary неизвестно", UsageFormatter.Format(usage));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{BODY_SENTINEL")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("true")]
    [InlineData("{\"request_count\":\"BODY_SENTINEL\"}")]
    [InlineData("{\"total_tokens\":1.5}")]
    [InlineData("{\"cached_input_tokens\":9223372036854775808}")]
    [InlineData("{\"total_cost_usd\":true}")]
    [InlineData("{\"limits\":{}}")]
    [InlineData("{\"limits\":[true]}")]
    [InlineData("{\"limits\":[{\"remaining_value\":\"0\"}]}")]
    [InlineData("{\"limits\":[{\"reset_at\":\"BODY_SENTINEL\"}]}")]
    [InlineData("{\"limits\":[{\"source\":123}]}")]
    [InlineData("{\"upstream_limits\":false}")]
    [InlineData("{\"account_pool_usage\":[]}")]
    [InlineData("{\"account_pool_usage\":{\"primary\":\"BODY_SENTINEL\"}}")]
    public async Task GetUsageAsync_InvalidShape_ThrowsSafeDiagnostic(string json)
    {
        using var http = CreateHttp(json);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new CodexLbClient(http).GetUsageAsync(new Uri("https://example.test"), "synthetic-key", CancellationToken.None));
        Assert.Equal("Invalid usage response.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Null(error.StatusCode);
        AssertDiagnostic(error, DiagnosticCode.UsageShape);
        Assert.DoesNotContain("BODY_SENTINEL", error.ToString());
    }

    [Theory]
    [InlineData(404, "UsageUnsupported")]
    [InlineData(405, "UsageUnsupported")]
    [InlineData(400, "HttpStatus")]
    [InlineData(401, "HttpStatus")]
    [InlineData(403, "HttpStatus")]
    [InlineData(429, "HttpStatus")]
    [InlineData(500, "HttpStatus")]
    public async Task GetUsageAsync_HttpFailure_NeverEmitsResponseBody(int status, string code)
    {
        using var http = CreateHttp("BODY_SENTINEL synthetic-key", (HttpStatusCode)status);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new CodexLbClient(http).GetUsageAsync(new Uri("https://example.test"), "synthetic-key", CancellationToken.None));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.DoesNotContain("BODY_SENTINEL", error.ToString());
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var output = new StringWriter();
        try
        {
            var diagnostics = new InvocationDiagnostics(output, root);
            diagnostics.Begin(CommandLineParser.Parse(["usage"]));
            diagnostics.SetStage(DiagnosticStage.UsageEndpoint);
            diagnostics.Report(error);
            var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
            Assert.Contains("Code: " + code, report);
            Assert.Contains("Stage: UsageEndpoint", report);
            Assert.DoesNotContain("BODY_SENTINEL", report + output);
            Assert.DoesNotContain("synthetic-key", report + output);
            Assert.DoesNotContain("/v1/models", report + output);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("bad key")]
    [InlineData("bad\r\nkey")]
    [InlineData("bad\u0001key")]
    public async Task GetUsageAsync_InvalidKey_RejectsBeforeHttp(string key)
    {
        var calls = 0;
        using var http = new HttpClient(new FakeHttpMessageHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.OK); }));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new CodexLbClient(http).GetUsageAsync(new Uri("https://example.test"), key, CancellationToken.None));
        AssertDiagnostic(error, DiagnosticCode.InvalidCredential);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GetUsageAsync_CancelledToken_PropagatesCancellationRatherThanShapeError()
    {
        using var http = CreateHttp("{}");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CodexLbClient(http).GetUsageAsync(new Uri("https://example.test"), "synthetic-key", cancellation.Token));
    }

    private static void AssertDiagnostic(Exception error, DiagnosticCode code)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var output = new StringWriter();
        try
        {
            var diagnostics = new InvocationDiagnostics(output, root);
            diagnostics.Begin(CommandLineParser.Parse(["usage"]));
            diagnostics.SetStage(DiagnosticStage.UsageEndpoint);
            diagnostics.Report(error);
            var report = File.ReadAllText(Assert.IsType<string>(diagnostics.ReportPath));
            Assert.Contains("Code: " + code, report);
            Assert.DoesNotContain("BODY_SENTINEL", report + output);
            Assert.DoesNotContain("synthetic-key", report + output);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static HttpClient CreateHttp(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        return new HttpClient(new FakeHttpMessageHandler(_ => new HttpResponseMessage(status) { Content = new StringContent(json) }));
    }
}
