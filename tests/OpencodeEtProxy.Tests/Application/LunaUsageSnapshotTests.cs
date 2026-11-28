using System.Text.Json;
using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Tests.Application;

public sealed class LunaUsageSnapshotTests
{
    [Fact]
    public void Projection_PreservesPersonalZeroAndMicroUsdAndOmitsInternalData()
    {
        var usage = new CodexLbUsage(Limits: [new("total_tokens", "week", 100, 100, 0, "all", null, "api_key_limit"), new("cost_usd", "weekly", 1_000_000, 750_000, 250_000, null, null, "api_key_limit"), new("tokens", "week", 100, 1, 99, null, null, "aggregate")], UpstreamLimits: [new(Source: "api_key_limit")], AccountPoolUsage: new(99, 98));
        var snapshot = LunaUsageSnapshot.Create(usage, "synthetic-key");
        Assert.Equal(2, snapshot.Limits.Count);
        Assert.Equal(0, snapshot.Limits[0].Remaining);
        Assert.Equal(0, snapshot.Limits[0].RemainingPercent);
        Assert.Equal(250_000, snapshot.Limits[1].Remaining);
        Assert.Equal(25, snapshot.Limits[1].RemainingPercent);
        Assert.DoesNotContain("pool", JsonSerializer.Serialize(snapshot), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("aggregate", JsonSerializer.Serialize(snapshot));
        Assert.Empty(LunaUsageSnapshot.Create(new CodexLbUsage(), "synthetic-key").Limits);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1L)]
    [InlineData(9_007_199_254_740_992L)]
    public void Projection_InvalidOrUnsafeCountersRemainUnknown(long? remaining)
    {
        var limit = Assert.Single(LunaUsageSnapshot.Create(new CodexLbUsage(Limits: [new(MaxValue: 100, RemainingValue: remaining, Source: "api_key_limit")]), "synthetic-key").Limits);
        Assert.Null(limit.Remaining);
        Assert.Null(limit.RemainingPercent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(9_007_199_254_740_992L)]
    public void Projection_UnusableMaximumDoesNotMeanUnlimited(long? maximum)
    {
        var limit = Assert.Single(LunaUsageSnapshot.Create(new CodexLbUsage(Limits: [new(MaxValue: maximum, RemainingValue: 0, Source: "api_key_limit")]), "synthetic-key").Limits);
        Assert.Null(limit.RemainingPercent);
    }

    [Fact]
    public void Projection_RedactsKeyBeforeTruncatingAndStripsControlAndBidiCharacters()
    {
        var usage = new CodexLbUsage(Limits: [new("synthetic-key", "week\u001b\u202e", 100, 1, 99, new string('x', 195) + "synthetic-key", null, "api_key_limit")]);
        var limit = Assert.Single(LunaUsageSnapshot.Create(usage, "synthetic-key").Limits);
        Assert.Equal("[REDACTED]", limit.Type);
        Assert.Equal("week", limit.Window);
        Assert.Equal(200, limit.Model!.Length);
        Assert.DoesNotContain("synthetic-key", JsonSerializer.Serialize(limit));
    }
}
