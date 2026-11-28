using System.Net;

using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Tests.Application;

public sealed class LunaUsageReaderTests
{
    [Fact]
    public async Task TrayFallback_UsesSavedPrivateOrLegacyConsoleServerWithoutPluginFiles()
    {
        using var environment = new LunaUsageTestEnvironment();
        File.Delete(Path.Combine(environment.Root, "connection.json"));
        var home = environment.Environment["CODEX_HOME"];
        LunaUsageTestEnvironment.WriteHome(home, "https://legacy-console.example.test", "synthetic-key", false);
        var endpoint = CodexCredentialResolver.ReadSavedEndpoint(home);
        Assert.Equal("legacy-console.example.test", endpoint!.Host);
        Assert.Equal("ok", (await environment.CreateReader().ReadAsync(endpoint.AbsoluteUri, CancellationToken.None)).GetProperty("status").GetString());
        environment.ExpectedKey = "synthetic-private-key";
        LunaUsageTestEnvironment.WriteHome(environment.PrivateHome, "https://private.example.test", "synthetic-private-key", true);
        var savedFiles = Directory.GetFiles(environment.PrivateHome).ToDictionary(path => path, File.ReadAllBytes);
        Assert.Equal("ok", (await environment.CreateReader().ReadAsync(endpoint.AbsoluteUri, CancellationToken.None)).GetProperty("status").GetString());
        Assert.All(savedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Equal(2, environment.Requests);
    }

    [Fact]
    public async Task AutomaticPrivateProfile_UsesSavedServerAndKeyWithoutChangingInheritedEnvironment()
    {
        using var environment = new LunaUsageTestEnvironment();
        environment.Environment["CODEXLB_API_KEY"] = "inherited-key";
        LunaUsageTestEnvironment.WriteHome(environment.Environment["CODEX_HOME"], "https://example.test", "normal-key", false);
        LunaUsageTestEnvironment.WriteHome(environment.PrivateHome, "https://saved.example.test", "synthetic-key", true);
        var before = Directory.GetFiles(environment.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var result = await environment.CreateReader().ReadAsync(CancellationToken.None);
        Assert.Equal("ok", result.GetProperty("status").GetString());
        Assert.Equal(0, result.GetProperty("limits")[0].GetProperty("remaining").GetInt64());
        Assert.Equal("inherited-key", environment.Environment["CODEXLB_API_KEY"]);
        Assert.DoesNotContain("pool", result.GetRawText());
        Assert.Equal(1, environment.Requests);
        foreach (var entry in before)
        {
            Assert.Equal(entry.Value, File.ReadAllBytes(entry.Key));
        }
    }

    [Fact]
    public async Task ExplicitHome_PreservesEnvironmentPriorityAndFallsBackToItsSavedCredential()
    {
        using var environment = new LunaUsageTestEnvironment();
        var home = environment.Environment["CODEX_HOME"];
        environment.Environment["LUNA_CODEX_HOME"] = home;
        environment.Environment["CODEXLB_API_KEY"] = "synthetic-key";
        LunaUsageTestEnvironment.WriteHome(home, "https://example.test", "saved-key", false);
        LunaUsageTestEnvironment.WriteHome(environment.PrivateHome, "https://example.test", "private-key", true);
        Assert.Equal("ok", (await environment.CreateReader().ReadAsync(CancellationToken.None)).GetProperty("status").GetString());
        environment.Environment.Remove("CODEXLB_API_KEY");
        environment.ExpectedKey = "saved-key";
        Assert.Equal("ok", (await environment.CreateReader().ReadAsync(CancellationToken.None)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task MissingOrMismatchedCredential_AndRelativeHome_ReturnUnavailableWithoutHttp()
    {
        using var environment = new LunaUsageTestEnvironment();
        LunaUsageTestEnvironment.WriteHome(environment.PrivateHome, "https://different.example.test", "saved-key", false);
        Assert.Equal("unavailable", (await environment.CreateReader().ReadAsync(CancellationToken.None)).GetProperty("status").GetString());
        environment.Environment["LUNA_CODEX_HOME"] = "relative-home";
        Assert.Equal("unavailable", (await environment.CreateReader().ReadAsync(CancellationToken.None)).GetProperty("status").GetString());
        Assert.Equal(0, environment.Requests);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task ProviderFailures_ReturnSafeUnavailableWithoutRawData(int status)
    {
        using var environment = new LunaUsageTestEnvironment();
        environment.Environment["CODEXLB_API_KEY"] = "synthetic-key";
        environment.StatusCode = (HttpStatusCode)status;
        environment.Body = "PRIVATE_BODY synthetic-key";
        var result = await environment.CreateReader().ReadAsync(CancellationToken.None);
        Assert.Equal("unavailable", result.GetProperty("status").GetString());
        Assert.DoesNotContain("PRIVATE_BODY", result.GetRawText());
        Assert.DoesNotContain("synthetic-key", result.GetRawText());
    }

    [Fact]
    public async Task CancelledRead_PropagatesCancellation()
    {
        using var environment = new LunaUsageTestEnvironment();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => environment.CreateReader().ReadAsync(cancellation.Token));
    }
}
