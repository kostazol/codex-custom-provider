using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Diagnostics;

namespace OpencodeEtProxy;

public sealed record LunaUsageSnapshot(string Status, DateTimeOffset FetchedAt, IReadOnlyList<LunaUsageLimit> Limits)
{
    public static LunaUsageSnapshot Create(CodexLbUsage usage, string apiKey)
    {
        var limits = (usage.Limits ?? []).Where(limit => limit?.Source == "api_key_limit").Select(limit =>
        {
            var max = Counter(limit!.MaxValue);
            var remaining = Counter(limit.RemainingValue);
            decimal? percent = max is > 0 && remaining is not null && remaining <= max ? Math.Round(remaining.Value / (decimal)max.Value * 100m, 1, MidpointRounding.AwayFromZero) : null;
            return new LunaUsageLimit(Label(limit.LimitType), Label(limit.LimitWindow), Label(limit.ModelFilter), max, Counter(limit.CurrentValue), remaining, percent, limit.ResetAt?.ToUniversalTime());
        }).ToArray();
        return new LunaUsageSnapshot("ok", DateTimeOffset.UtcNow, limits);

        static long? Counter(long? value)
        {
            return value is >= 0 and <= 9_007_199_254_740_991 ? value : null;
        }

        string? Label(string? value)
        {
            if (value is null)
            {
                return null;
            }

            var safe = string.Concat(SecretRedactor.Redact(value, apiKey).Where(character => !char.IsControl(character) && character is not (>= '\u202a' and <= '\u202e') and not (>= '\u2066' and <= '\u2069'))).Trim();
            return safe.Length == 0 ? null : safe[..Math.Min(safe.Length, 200)];
        }
    }
}
