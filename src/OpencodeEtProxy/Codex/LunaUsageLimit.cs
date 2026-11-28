namespace OpencodeEtProxy;

public sealed record LunaUsageLimit(string? Type, string? Window, string? Model, long? Max, long? Current, long? Remaining, decimal? RemainingPercent, DateTimeOffset? ResetAt);
