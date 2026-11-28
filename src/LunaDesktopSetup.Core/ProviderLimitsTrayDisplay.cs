using System.Globalization;
using System.Text.Json;
using OpencodeEtProxy;
using OpencodeEtProxy.Codex;

namespace LunaDesktopSetup.Core;

public sealed record ProviderLimitsTrayDisplay(string RemainingText, string AmountText, decimal? Percent, string TooltipText, string Details)
{
    public static ProviderLimitsTrayDisplay FromUsage(JsonElement data)
    {
        var unavailable = new ProviderLimitsTrayDisplay("Лимиты недоступны", "—", null, CustomProviderLimits.DisplayName + "\nЛимиты недоступны", "Не удалось получить личные лимиты. Обновление повторится автоматически.");
        try
        {
            var snapshot = data.Deserialize<LunaUsageSnapshot>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (snapshot is not { Status: "ok", Limits: not null })
            {
                return unavailable;
            }

            var culture = CultureInfo.GetCultureInfo("ru-RU");
            var limits = snapshot.Limits.Where(limit => limit is not null).ToArray();
            var general = limits.Where(limit => string.IsNullOrWhiteSpace(limit.Model)).ToArray();
            var candidates = general.Length > 0 ? general : limits;
            var selected = candidates.OrderBy(limit => Percentage(limit.RemainingPercent) ?? decimal.MaxValue).FirstOrDefault();
            var percent = Percentage(selected?.RemainingPercent);
            var details = limits.Select(limit =>
            {
                var type = limit.Type switch
                {
                    "cost_usd" => "Стоимость",
                    "requests" => "Запросы",
                    "tokens" or "total_tokens" => "Токены",
                    "input_tokens" => "Входные токены",
                    "output_tokens" => "Выходные токены",
                    "credits" => "Кредиты",
                    _ => "Личный лимит"
                };
                var window = limit.Window switch
                {
                    "hour" or "hourly" => "час",
                    "day" or "daily" => "день",
                    "week" or "weekly" => "неделя",
                    "month" or "monthly" => "месяц",
                    "total" => "за всё время",
                    _ => "период неизвестен"
                };
                var model = string.IsNullOrWhiteSpace(limit.Model) ? "" : " · " + limit.Model;
                var reset = limit.ResetAt is { } date ? date.ToLocalTime().ToString("dd.MM.yyyy HH:mm", culture) : "неизвестен";
                return type + " · " + window + model + Environment.NewLine + "Осталось " + Counter(limit.Remaining, limit.Type) + " из " + Counter(limit.Max, limit.Type) + Environment.NewLine + "Сброс " + reset;
            });
            var description = limits.Length == 0 ? "Сервер не передал личные лимиты." : string.Join(Environment.NewLine + Environment.NewLine, details);
            var fetched = snapshot.FetchedAt == default ? "Время получения неизвестно" : "Получено " + snapshot.FetchedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", culture);
            var percentage = percent is { } value ? value.ToString("0.#", culture) + "%" : "Остаток неизвестен";
            var amount = selected is null ? "—" : Counter(selected.Remaining, selected.Type);
            var tooltip = CustomProviderLimits.DisplayName + "\n" + percentage + " · " + amount;
            if (tooltip.Length > 63)
            {
                tooltip = CustomProviderLimits.DisplayName + "\n" + percentage;
            }

            if (selected?.ResetAt is { } resetAt)
            {
                var resetLine = "\nСброс " + resetAt.ToLocalTime().ToString("dd.MM HH:mm", culture);
                if (tooltip.Length + resetLine.Length <= 63)
                {
                    tooltip += resetLine;
                }
            }

            return new ProviderLimitsTrayDisplay(percent is not null ? "Осталось " + percentage : percentage, amount, percent, tooltip, description + Environment.NewLine + Environment.NewLine + fetched);

            static decimal? Percentage(decimal? value)
            {
                return value is >= 0 and <= 100 ? value : null;
            }

            string Counter(long? value, string? type)
            {
                if (value is null or < 0 or > 9_007_199_254_740_991)
                {
                    return "неизвестно";
                }

                if (type == "cost_usd")
                {
                    return (value.Value / 1_000_000m).ToString("0.00####", culture) + " USD";
                }

                var units = type switch
                {
                    "requests" => " запр.",
                    "tokens" or "total_tokens" or "input_tokens" or "output_tokens" => " ток.",
                    "credits" => " кредитов",
                    _ => ""
                };
                return value.Value.ToString("N0", culture) + units;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or NotSupportedException)
        {
            return unavailable;
        }
    }
}
