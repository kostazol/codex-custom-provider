using System.Text.Json;
using OpencodeEtProxy;
using OpencodeEtProxy.CodexLb;

namespace LunaDesktopSetup.Core.Tests;

public sealed class ProviderLimitsTrayDisplayTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(50)]
    [InlineData(75)]
    [InlineData(100)]
    public void PersonalQuota_PreservesPercentageAmountResetAndTooltipBounds(int percent)
    {
        var snapshot = LunaUsageSnapshot.Create(new CodexLbUsage(Limits: [new(LimitType: "cost_usd", LimitWindow: "week", MaxValue: 10_000_000, RemainingValue: percent * 100_000, ResetAt: DateTimeOffset.UtcNow.AddDays(1), Source: "api_key_limit")]), "synthetic-key");
        var data = JsonSerializer.SerializeToElement(snapshot, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var display = ProviderLimitsTrayDisplay.FromUsage(data);

        Assert.Equal(percent, display.Percent);
        Assert.Equal("Осталось " + percent + "%", display.RemainingText);
        Assert.EndsWith(" USD", display.AmountText);
        Assert.Contains("Custom Provider Limits", display.TooltipText);
        Assert.InRange(display.TooltipText.Length, 1, 63);
        Assert.Contains("Сброс", display.Details);
        Assert.Contains("Получено", display.Details);
        if (percent == 0)
        {
            Assert.Equal("0,00 USD", display.AmountText);
        }
    }

    [Fact]
    public void Selection_PrefersTightestGeneralLimitAndPreservesAllPersonalDetails()
    {
        var snapshot = LunaUsageSnapshot.Create(new CodexLbUsage(Limits:
        [
            new(LimitType: "cost_usd", MaxValue: 10_000_000, RemainingValue: 6_300_000, Source: "api_key_limit"),
            new(LimitType: "requests", MaxValue: 100, RemainingValue: 25, Source: "api_key_limit"),
            new(LimitType: "tokens", ModelFilter: "specific-model", MaxValue: 100, RemainingValue: 0, Source: "api_key_limit"),
            new(LimitType: "pool-internal", MaxValue: 100, RemainingValue: 1, Source: "account_pool")
        ]), "synthetic-key");
        var display = ProviderLimitsTrayDisplay.FromUsage(JsonSerializer.SerializeToElement(snapshot));

        Assert.Equal(25, display.Percent);
        Assert.Equal("25 запр.", display.AmountText);
        Assert.Contains("6,30 USD", display.Details);
        Assert.Contains("specific-model", display.Details);
        Assert.DoesNotContain("pool", JsonSerializer.Serialize(display), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synthetic-key", JsonSerializer.Serialize(display));
    }

    [Theory]
    [InlineData("""{"status":"ok","limits":[]}""")]
    [InlineData("""{"status":"ok","limits":[null]}""")]
    [InlineData("""{"status":"ok","limits":[{"type":"cost_usd","remaining":9007199254740992,"remainingPercent":101}]}""")]
    [InlineData("""{"status":"unavailable","message":"PRIVATE_BODY synthetic-key"}""")]
    [InlineData("""{}""")]
    public void UnknownOrUnavailableQuota_DoesNotInferAnUnlimitedOrPreviousBalance(string json)
    {
        using var document = JsonDocument.Parse(json);
        var display = ProviderLimitsTrayDisplay.FromUsage(document.RootElement);

        Assert.Null(display.Percent);
        Assert.DoesNotContain("100%", display.TooltipText);
        Assert.DoesNotContain("PRIVATE_BODY", display.Details);
        Assert.DoesNotContain("synthetic-key", display.Details);
        Assert.InRange(display.TooltipText.Length, 1, 63);
    }
}
