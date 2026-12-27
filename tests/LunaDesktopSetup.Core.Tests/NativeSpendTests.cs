using System.Net;
using OpencodeEtProxy.Codex;

namespace LunaDesktopSetup.Core.Tests;

public sealed class NativeSpendTests
{
    private const string Address = "https://provider.example.test/team";
    private const string Monthly = """{"limits":[{"limit_type":"cost_usd","source":"api_key_limit","limit_window":"monthly"}]}""";
    private const string Budget = """{"reached":false,"usage_periods":[{"period":"month","period_start":1,"period_end":2,"current_usage_amount":{"amount":"4.000000","unit":"usd"},"effective_usage_limit":{"amount":"20.000000","unit":"usd"}}]}""";

    [Fact]
    public async Task InstallWithMonthlyBudgetEnablesNativeUsageWithoutLoginOrPlugins()
    {
        using var env = new SetupTestEnvironment();
        env.HttpHandler.UsageResponse = Monthly;
        env.HttpHandler.NativeResponse = Budget;
        var request = new DesktopSetupRequest(Address, "test-only", false, false);
        var service = env.CreateService();
        var check = await service.VerifyAsync(request, CancellationToken.None);
        Assert.True(check.Success, check.Message);
        Assert.True(check.NativeUsageAvailable);
        Assert.Contains("/status", check.Message);
        var result = await service.ApplyAsync(request, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.True((await service.DetectAsync(CancellationToken.None)).Provider.HasNativeUsage);
        Assert.False(result.PluginInstalled);
        Assert.False(result.PrivateProfileApplied);
        var config = File.ReadAllText(Path.Combine(env.Paths.CodexHome, "config.toml"));
        Assert.Contains("usage_url = \"" + Address + "/v1/usage/me?display=percent\"", config);
        Assert.Contains("requires_openai_auth = false", config);
        Assert.DoesNotContain("test-only", config);
        Assert.All(env.HttpHandler.Keys, key => Assert.Equal("test-only", key));
        Assert.Equal(2, env.HttpHandler.Requests.Count(url => url.AbsoluteUri == Address + "/v1/usage/me?display=percent"));
    }

    [Theory]
    [InlineData("account", "7d", "аккаунт", "7 дней")]
    [InlineData("pool", "monthly", "пул аккаунтов", "30 дней")]
    [InlineData("api_key", "5h", "ключ", "5 ч")]
    public async Task ScopedQuotaWithoutMonthlySpendUsesSameOrigin(string source, string window, string label, string duration)
    {
        using var env = new SetupTestEnvironment();
        env.HttpHandler.ScopedUsage = true;
        env.HttpHandler.NativeResponse = Budget.Replace("4.000000", "59.000000").Replace("20.000000", "100.00")
            .Insert(1, $$""" "quota":{"source":"{{source}}","limit_window":"{{window}}","display_scale":"percent","remaining_percent":41},""");
        var request = new DesktopSetupRequest(Address, "test-only", false, false);
        var service = env.CreateService();
        var check = await service.VerifyAsync(request, CancellationToken.None);
        Assert.True(check.NativeUsageAvailable, check.Message);
        Assert.Contains(label, check.Message);
        Assert.Contains(duration, check.Message);
        Assert.Contains("41%", check.Message);
        Assert.Contains("$100", check.Message);
        var result = await service.ApplyAsync(request, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        var config = File.ReadAllText(Path.Combine(env.Paths.CodexHome, "config.toml"));
        Assert.Contains(Address + "/v1/usage/me?display=percent", config);
        Assert.DoesNotContain("test-only", config);
    }

    [Theory]
    [InlineData(404, "{}")]
    [InlineData(200, "bogus")]
    [InlineData(200, """{"reached":false,"usage_periods":[{"period":123}]}""")]
    public async Task IncompatibleEndpointDoesNotBreakInstallation(int status, string response)
    {
        using var env = new SetupTestEnvironment();
        env.HttpHandler.UsageResponse = Monthly;
        env.HttpHandler.NativeResponse = response;
        env.HttpHandler.NativeStatus = (HttpStatusCode)status;
        var result = await env.CreateService().ApplyAsync(new DesktopSetupRequest(Address, "test-only", false, false), CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("usage_url", File.ReadAllText(Path.Combine(env.Paths.CodexHome, "config.toml")));
    }

    [Fact]
    public void UpgradeOnlyTheOldMonthlyAddressOnTheSameServer()
    {
        var editor = new CodexConfigEditor();
        var connection = new OpencodeEtProxy.CodexLb.CodexLbConnection(Address);
        var current = editor.Apply("", connection.CodexBaseUri, configureNativeUsage: true);
        var original = current.Replace("?display=percent", "");
        Assert.Equal(current, editor.EnableNativeUsage(original, connection));
        var foreign = original.Replace(Address + "/v1/usage/me", "https://foreign.example.test/usage");
        Assert.Throws<FormatException>(() => editor.EnableNativeUsage(foreign, connection));
    }

    [Fact]
    public void ChangingServerDoesNotSendTheNewKeyToTheOldGateway()
    {
        var editor = new CodexConfigEditor();
        var previous = new Uri(Address + "/backend-api/codex");
        var config = editor.Apply("", previous, configureNativeUsage: true);
        Assert.Equal(config, editor.Apply(config, previous, configureNativeUsage: true));
        var next = editor.Apply(config, new Uri("https://other.example.test/backend-api/codex"));
        Assert.DoesNotContain(Address, next);
        Assert.Contains("https://other.example.test/v1/usage/me", next);
        var custom = config.Replace(Address + "/v1/usage/me?display=percent", "https://foreign.example.test/usage");
        Assert.Throws<FormatException>(() => editor.Apply(custom, previous, configureNativeUsage: true));
        var conflicts = new List<string>();
        Assert.DoesNotContain("usage_url", editor.Restore("", config, config + "\n# manual edit\n", conflicts));
        Assert.Empty(conflicts);
    }
}
