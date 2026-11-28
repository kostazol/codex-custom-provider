using System.Globalization;
using System.Text.Json;
using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Tests.CodexLb;

public sealed class UsageFormatterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Format_PersonalAndAggregateLimits_SeparatesAndDeduplicatesFallback(bool explicitUpstream)
    {
        var personal = new CodexLbUsageLimit("requests", "day", 10, 10, 0, "personal-model", Source: "api_key_limit");
        var aggregate = new CodexLbUsageLimit("tokens", "hour", 100, 20, 80, "global-model", Source: "aggregate");
        var other = new CodexLbUsageLimit("requests", "day", 3, 1, 2, "unknown-model", Source: "future-source");
        var usage = new CodexLbUsage(Limits: [personal, aggregate, other], UpstreamLimits: explicitUpstream ? [aggregate with { }] : null);

        var text = UsageFormatter.Format(usage);

        var personalStart = text.IndexOf("Личные лимиты API key", StringComparison.Ordinal);
        var globalStart = text.IndexOf("Глобальный eligible upstream pool", StringComparison.Ordinal);
        var otherStart = text.IndexOf("Лимиты с неизвестным источником", StringComparison.Ordinal);
        Assert.True(personalStart >= 0 && globalStart > personalStart && otherStart > globalStart);
        var personalText = text[personalStart..globalStart];
        var globalText = text[globalStart..otherStart];
        Assert.Contains("personal-model", personalText);
        Assert.Contains("осталось: 0", personalText);
        Assert.DoesNotContain("global-model", personalText);
        Assert.Contains("global-model", globalText);
        Assert.DoesNotContain("personal-model", globalText);
        Assert.Equal(2, text.Split("global-model", StringSplitOptions.None).Length);
        Assert.Contains("не личная квота и не назначенный ключу pool", globalText);
        Assert.Contains("unknown-model", text[otherStart..]);
    }

    [Fact]
    public void Format_DistinctUpstreamLimits_KeepsDifferentWindowsAndFilters()
    {
        var limit = new CodexLbUsageLimit("tokens", "day", 100, 25, 75, "model-a", Source: "aggregate");
        var text = UsageFormatter.Format(new CodexLbUsage(Limits: [limit], UpstreamLimits: [limit with { LimitWindow = "hour" }, limit with { ModelFilter = "model-b" }]));
        Assert.Equal(4, text.Split("source: aggregate", StringSplitOptions.None).Length);
        Assert.Contains("tokens / hour", text);
        Assert.Contains("model_filter: model-b", text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Format_UndisclosedLimitsAndPool_NeverClaimsUnlimited(bool empty)
    {
        var text = UsageFormatter.Format(new CodexLbUsage(Limits: empty ? [] : null, UpstreamLimits: empty ? [] : null));
        Assert.Equal(3, text.Split("Нет раскрытых лимитов; остаток неизвестен.", StringSplitOptions.None).Length);
        Assert.Contains("Запросы: неизвестно; токены: неизвестно", text);
        Assert.Contains("primary неизвестно; secondary неизвестно", text);
        Assert.Contains("не означают безлимит", text);
        Assert.Contains("свежесть данных неизвестна", text);
        Assert.Contains("Context meter клиента не показывает эту квоту", text);
    }

    [Theory]
    [InlineData(null, null, "primary неизвестно; secondary неизвестно")]
    [InlineData(0, 100, "primary 0%; secondary 100%")]
    [InlineData(25, null, "primary 25%; secondary неизвестно")]
    public void Format_PoolPercentages_DistinguishesZeroAndUnknown(int? primary, int? secondary, string expected)
    {
        Assert.Contains(expected, UsageFormatter.Format(new CodexLbUsage(AccountPoolUsage: new CodexLbAccountPoolUsage(primary, secondary))));
    }

    [Fact]
    public void Format_CostCounters_ConvertsMicroUsdOnlyInTextAndUsesInvariantCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var limit = new CodexLbUsageLimit("cost_usd", "day", 2_000_000, 1_234_567, 765_433, ResetAt: new DateTimeOffset(2026, 9, 8, 12, 0, 0, TimeSpan.FromHours(2)), Source: "api_key_limit");
            var usage = new CodexLbUsage(12, 1234, 234, 1.234567m, [limit], [limit with { Source = "aggregate" }], new CodexLbAccountPoolUsage(12.5m));
            var text = UsageFormatter.Format(usage);
            Assert.Contains("стоимость: 1.234567 USD", text);
            Assert.Contains("использовано: 1.234567 USD; максимум: 2 USD; осталось: 0.765433 USD", text);
            Assert.Contains("reset UTC: 2026-09-08T10:00:00.0000000+00:00", text);
            Assert.Contains("primary 12.5%", text);

            using var json = JsonDocument.Parse(UsageFormatter.FormatJson(usage));
            var root = json.RootElement;
            Assert.Equal(12, root.GetProperty("request_count").GetInt64());
            Assert.Equal(1234, root.GetProperty("total_tokens").GetInt64());
            Assert.Equal(234, root.GetProperty("cached_input_tokens").GetInt64());
            Assert.Equal(1.234567m, root.GetProperty("total_cost_usd").GetDecimal());
            foreach (var name in new[] { "limits", "upstream_limits" })
            {
                var entry = root.GetProperty(name)[0];
                Assert.Equal("cost_usd", entry.GetProperty("limit_type").GetString());
                Assert.Equal(2_000_000, entry.GetProperty("max_value").GetInt64());
                Assert.Equal(1_234_567, entry.GetProperty("current_value").GetInt64());
                Assert.Equal(765_433, entry.GetProperty("remaining_value").GetInt64());
            }

            Assert.Equal(12.5m, root.GetProperty("account_pool_usage").GetProperty("primary").GetDecimal());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("account_pool_usage").GetProperty("secondary").ValueKind);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Format_NullCostAndControlCharacters_PreservesUnknownAndSanitizesText()
    {
        var text = UsageFormatter.Format(new CodexLbUsage(Limits: [null, new CodexLbUsageLimit("cost_usd", "day\n", ModelFilter: "a\u001bb", Source: "api_key_limit")]));
        Assert.Contains("использовано: неизвестно USD; максимум: неизвестно USD; осталось: неизвестно USD", text);
        Assert.Contains("cost_usd / day?", text);
        Assert.Contains("model_filter: a?b", text);
        Assert.Contains("source: неизвестно", text);
        using var json = JsonDocument.Parse(UsageFormatter.FormatJson(new CodexLbUsage()));
        Assert.All(json.RootElement.EnumerateObject(), property => Assert.Equal(JsonValueKind.Null, property.Value.ValueKind));
    }
}
