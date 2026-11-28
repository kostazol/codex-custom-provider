namespace OpencodeEtProxy.Codex;

public static class CustomProviderLimits
{
    public const string PluginName = "custom-provider-limits";
    public const string MarketplaceName = "custom-provider-local";
    public const string PluginId = PluginName + "@" + MarketplaceName;
    public const string DisplayName = "Custom Provider Limits";
    public const string LegacyPluginName = "luna-limits";
    public const string LegacyMarketplaceName = "luna-local";
    public const string LegacyPluginId = LegacyPluginName + "@" + LegacyMarketplaceName;
    public const string ProfileMarker = "# Managed by Custom Provider Limits.";
    public const string LegacyProfileMarker = "# Managed by Luna Limits.";

    public static IReadOnlyList<(string PluginName, string MarketplaceName)> Registrations { get; } = Array.AsReadOnly(new[] { (PluginName, MarketplaceName), (LegacyPluginName, LegacyMarketplaceName) });
}
