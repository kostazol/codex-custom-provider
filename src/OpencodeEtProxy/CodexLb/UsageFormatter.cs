using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpencodeEtProxy.CodexLb;

public static class UsageFormatter
{
    internal static JsonSerializerOptions JsonOptions { get; } = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public static string FormatJson(CodexLbUsage usage)
    {
        return JsonSerializer.Serialize(usage, JsonOptions);
    }

    public static string FormatSummary(CodexLbUsage usage, TimeZoneInfo? timeZone = null)
    {
        var limits = (usage.Limits ?? []).Where(limit => limit?.Source == "api_key_limit").Select(limit => limit!).Distinct().ToArray();
        if (limits.Length == 0) return "Данные о вашем лимите недоступны.";

        var output = new StringBuilder();
        for (var index = 0; index < limits.Length; index++)
        {
            var limit = limits[index];
            if (index > 0) output.AppendLine().AppendLine();
            if (limits.Length > 1)
            {
                var title = limit.LimitWindow?.ToLowerInvariant() switch
                {
                    "hour" or "hourly" => "Часовой лимит",
                    "day" or "daily" => "Дневной лимит",
                    "week" or "weekly" or "7d" => "Недельный лимит",
                    "month" or "monthly" => "Месячный лимит",
                    _ => $"Лимит №{index + 1}"
                };
                var kind = limit.LimitType switch { "cost_usd" => "расходы", "requests" => "запросы", "tokens" => "токены", _ => null };
                output.AppendLine(kind is null ? title : $"{title} ({kind})");
            }
            if (!string.IsNullOrWhiteSpace(limit.ModelFilter)) output.AppendLine($"Для модели {Text(limit.ModelFilter)}");

            var current = limit.CurrentValue;
            if (current is null && limit.MaxValue is > 0 && limit.RemainingValue is >= 0 && limit.RemainingValue <= limit.MaxValue)
                current = limit.MaxValue - limit.RemainingValue;
            if (limit.MaxValue is > 0 && current is >= 0)
            {
                var percent = current.Value / (decimal)limit.MaxValue.Value * 100m;
                var value = percent is > 0 and < 0.01m ? "менее 0,01" : percent.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU"));
                output.AppendLine($"Использовано: {value}% из 100%.");
            }
            else output.AppendLine("Расход лимита неизвестен.");

            if (limit.ResetAt is { } reset)
            {
                var local = TimeZoneInfo.ConvertTime(reset, timeZone ?? TimeZoneInfo.Local);
                output.Append($"Сброс: {local.ToString("dd.MM.yyyy 'в' HH:mm", CultureInfo.InvariantCulture)} (время компьютера).");
            }
            else output.Append("Время сброса неизвестно.");
        }
        return output.ToString();
    }

    public static string Format(CodexLbUsage usage)
    {
        var output = new StringBuilder();
        output.AppendLine("codex-lb usage: снимок сервера; свежесть данных неизвестна.");
        output.AppendLine($"Запросы: {Number(usage.RequestCount)}; токены: {Number(usage.TotalTokens)}; cached input tokens: {Number(usage.CachedInputTokens)}; стоимость: {Number(usage.TotalCostUsd)} USD.");
        AppendLimits(output, "Личные лимиты API key", usage.Limits?.Where(limit => limit?.Source == "api_key_limit"));
        var upstream = (usage.UpstreamLimits ?? []).Concat((usage.Limits ?? []).Where(limit => limit?.Source == "aggregate")).Distinct();
        AppendLimits(output, "Глобальный eligible upstream pool (не личная квота и не назначенный ключу pool)", upstream);
        var other = usage.Limits?.Where(limit => limit is null || limit.Source is not ("api_key_limit" or "aggregate")).ToArray();
        if (other is { Length: > 0 })
        {
            AppendLimits(output, "Лимиты с неизвестным источником (не личная квота)", other);
        }

        output.AppendLine($"Назначенный ключу account pool, остаток: primary {Percent(usage.AccountPoolUsage?.Primary)}; secondary {Percent(usage.AccountPoolUsage?.Secondary)}.");
        output.Append("Неизвестные/скрытые данные и пустые списки не означают безлимит. Context meter клиента не показывает эту квоту.");
        return output.ToString();
    }

    private static void AppendLimits(StringBuilder output, string title, IEnumerable<CodexLbUsageLimit?>? limits)
    {
        output.AppendLine(title + ":");
        var entries = limits?.ToArray();
        if (entries is null || entries.Length == 0)
        {
            output.AppendLine("  Нет раскрытых лимитов; остаток неизвестен.");
            return;
        }

        foreach (var limit in entries)
        {
            output.AppendLine($"  {Text(limit?.LimitType)} / {Text(limit?.LimitWindow)}; model_filter: {Text(limit?.ModelFilter)}; source: {Text(limit?.Source)}; использовано: {Counter(limit?.CurrentValue, limit?.LimitType)}; максимум: {Counter(limit?.MaxValue, limit?.LimitType)}; осталось: {Counter(limit?.RemainingValue, limit?.LimitType)}; reset UTC: {limit?.ResetAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "неизвестно"}.");
        }
    }

    private static string Counter(long? value, string? type)
    {
        return type == "cost_usd" ? Number(value / 1_000_000m) + " USD" : Number(value);
    }

    private static string Number(decimal? value)
    {
        return value?.ToString("0.######", CultureInfo.InvariantCulture) ?? "неизвестно";
    }

    private static string Percent(decimal? value)
    {
        return value is null ? "неизвестно" : Number(value) + "%";
    }

    private static string Text(string? value)
    {
        return value is null ? "неизвестно" : string.Concat(value.Select(character => char.IsControl(character) ? '?' : character));
    }
}
