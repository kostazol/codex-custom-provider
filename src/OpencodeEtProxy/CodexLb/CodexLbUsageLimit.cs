namespace OpencodeEtProxy.CodexLb;

public sealed record CodexLbUsageLimit(string? LimitType = null, string? LimitWindow = null, long? MaxValue = null, long? CurrentValue = null, long? RemainingValue = null, string? ModelFilter = null, DateTimeOffset? ResetAt = null, string? Source = null);
