namespace OpencodeEtProxy.CodexLb;

public sealed record CodexLbUsage(long? RequestCount = null, long? TotalTokens = null, long? CachedInputTokens = null, decimal? TotalCostUsd = null, IReadOnlyList<CodexLbUsageLimit?>? Limits = null, IReadOnlyList<CodexLbUsageLimit?>? UpstreamLimits = null, CodexLbAccountPoolUsage? AccountPoolUsage = null);
