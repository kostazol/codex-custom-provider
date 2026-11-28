using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Tests.CodexLb;

public sealed class UsageSummaryFormatterTests
{
    private static readonly TimeZoneInfo ComputerTime = TimeZoneInfo.CreateCustomTimeZone("test-local", TimeSpan.FromHours(7), "test", "test");
    private static readonly DateTimeOffset Reset = new(2026, 9, 30, 7, 37, 47, TimeSpan.Zero);

    [Fact]
    public void Summary_UsesPersonalPercentageAndComputerTime_IgnoresSharedPoolAndTotals()
    {
        var personal = new CodexLbUsageLimit("cost_usd", "weekly", 10_000_000, 85_945, 9_914_055, ResetAt: Reset, Source: "api_key_limit");
        var shared = new CodexLbUsageLimit("credits", "7d", 37_800, 1134, 36_666, Source: "aggregate");
        var usage = new CodexLbUsage(61, 744194, 482560, 0.408924m, [personal, shared], [shared], new CodexLbAccountPoolUsage(Secondary: 97));
        Assert.Equal($"Использовано: 0,86% из 100%.{Environment.NewLine}Сброс: 30.09.2026 в 14:37 (время компьютера).", UsageFormatter.FormatSummary(usage, ComputerTime));
    }

    [Theory]
    [InlineData(0, 100, 100, "0")]
    [InlineData(25, 100, 75, "25")]
    [InlineData(100, 100, 0, "100")]
    [InlineData(120, 100, 0, "120")]
    [InlineData(null, 100, 75, "25")]
    [InlineData(1, 100000, 99999, "менее 0,01")]
    public void Summary_HandlesZeroExhaustionAndRemainingOnlyWithoutRoundingTinyUseToZero(int? current, int max, int remaining, string percent)
    {
        var limit = new CodexLbUsageLimit("requests", "day", max, current, remaining, Source: "api_key_limit");
        Assert.Equal($"Использовано: {percent}% из 100%.{Environment.NewLine}Время сброса неизвестно.", UsageFormatter.FormatSummary(new CodexLbUsage(Limits: [limit])));
    }

    [Fact]
    public void Summary_AbsentPersonalLimits_NeverSubstitutesSharedPool()
    {
        var shared = new CodexLbUsageLimit("tokens", "day", 100, 25, 75, Source: "aggregate");
        foreach (var limits in new IReadOnlyList<CodexLbUsageLimit?>?[] { null, [], [null, shared, shared with { Source = "unknown" }] })
            Assert.Equal("Данные о вашем лимите недоступны.", UsageFormatter.FormatSummary(new CodexLbUsage(Limits: limits, UpstreamLimits: [shared], AccountPoolUsage: new CodexLbAccountPoolUsage(99, 99))));
    }

    [Theory]
    [InlineData(null, 100, null)]
    [InlineData(1, null, null)]
    [InlineData(0, 0, 0)]
    [InlineData(-1, 100, 100)]
    [InlineData(null, 100, 101)]
    [InlineData(null, 100, -1)]
    public void Summary_UnknownOrInvalidCounters_PreservesUnknownAndStillShowsKnownReset(int? current, int? max, int? remaining)
    {
        var limit = new CodexLbUsageLimit(MaxValue: max, CurrentValue: current, RemainingValue: remaining, ResetAt: Reset, Source: "api_key_limit");
        Assert.Equal($"Расход лимита неизвестен.{Environment.NewLine}Сброс: 30.09.2026 в 14:37 (время компьютера).", UsageFormatter.FormatSummary(new CodexLbUsage(Limits: [limit]), ComputerTime));
    }

    [Fact]
    public void Summary_MultipleLimits_AreSeparateAndModelScopeIsVisible()
    {
        var daily = new CodexLbUsageLimit("requests", "day", 10, 5, ModelFilter: "model-a", Source: "api_key_limit");
        var weekly = new CodexLbUsageLimit("cost_usd", "weekly", 100, 25, Source: "api_key_limit");
        var text = UsageFormatter.FormatSummary(new CodexLbUsage(Limits: [daily, daily with { }, weekly]));
        Assert.Equal($"Дневной лимит (запросы){Environment.NewLine}Для модели model-a{Environment.NewLine}Использовано: 50% из 100%.{Environment.NewLine}Время сброса неизвестно.{Environment.NewLine}{Environment.NewLine}Недельный лимит (расходы){Environment.NewLine}Использовано: 25% из 100%.{Environment.NewLine}Время сброса неизвестно.", text);
    }

    [Fact]
    public void Summary_LocalConversion_UsesOffsetAtResetDateIncludingDaylightSaving()
    {
        var transition = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 1);
        var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 11, 1);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1), transition, end);
        var zone = TimeZoneInfo.CreateCustomTimeZone("test-dst", TimeSpan.FromHours(-5), "test", "test", "test DST", [rule]);
        var limit = new CodexLbUsageLimit(MaxValue: 100, CurrentValue: 25, ResetAt: new DateTimeOffset(2026, 9, 30, 2, 37, 0, TimeSpan.Zero), Source: "api_key_limit");
        Assert.Contains("Сброс: 29.09.2026 в 22:37 (время компьютера).", UsageFormatter.FormatSummary(new CodexLbUsage(Limits: [limit]), zone));
    }
}
