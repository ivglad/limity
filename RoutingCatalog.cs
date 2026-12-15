using Limity.Models;

namespace Limity;

public sealed record RoutingOption(string Value, string Title, string Description);

public static class RoutingCatalog
{
    public static readonly RoutingOption[] ProviderOptions =
    [
        new("priority", "По приоритету", "Выбирать аккаунт с меньшим номером приоритета"),
        new("fill-first", "Заполнять первый", "Использовать первый доступный аккаунт, пока у него есть квота"),
        new("round-robin", "По кругу", "Равномерно чередовать аккаунты"),
        new("p2c", "Power of two choices", "Из двух случайных аккаунтов выбрать менее загруженный"),
        new("random", "Случайный", "Выбирать случайный аккаунт"),
        new("least-used", "Реже используемый", "Выбирать аккаунт с наименьшим числом запросов"),
        new("expiry-first", "Сначала с ближайшим сбросом", "Предпочитать аккаунт, чья квота сбрасывается раньше")
    ];

    private static RoutingOption? Find(string value) =>
        ProviderOptions.FirstOrDefault(o => string.Equals(o.Value, value, StringComparison.OrdinalIgnoreCase));

    public static string ShortLabel(string provider, RoutingState? routing)
    {
        var own = routing?.StrategyFor(provider);
        if (!string.IsNullOrWhiteSpace(own)) return own;
        var global = routing?.GlobalFallbackStrategy;
        return string.IsNullOrWhiteSpace(global) ? "глобально" : $"глобально: {global}";
    }

    public static string FullLabel(string provider, RoutingState? routing)
    {
        var own = routing?.StrategyFor(provider);
        if (string.IsNullOrWhiteSpace(own))
        {
            var global = routing?.GlobalFallbackStrategy;
            return string.IsNullOrWhiteSpace(global) ? "Как глобально" : $"Как глобально ({global})";
        }
        var option = Find(own);
        return option != null ? $"{option.Title} ({own})" : own;
    }

    public static string Tooltip(string provider, RoutingState? routing)
    {
        var own = routing?.StrategyFor(provider);
        if (!string.IsNullOrWhiteSpace(own))
            return $"Стратегия выбора аккаунтов для провайдера {ProviderCatalog.Title(provider)}: {own}. Нажмите, чтобы изменить.";
        var global = routing?.GlobalFallbackStrategy;
        return string.IsNullOrWhiteSpace(global)
            ? "Стратегия не переопределена — действует глобальная стратегия OmniRoute. Нажмите, чтобы изменить."
            : $"Стратегия не переопределена — действует глобальная стратегия OmniRoute: {global}. Нажмите, чтобы изменить.";
    }

    public static List<RoutingOption> MenuOptions(string provider, RoutingState? routing)
    {
        var result = new List<RoutingOption>();
        var global = routing?.GlobalFallbackStrategy;
        var inheritTitle = string.IsNullOrWhiteSpace(global) ? "Как глобально" : $"Как глобально ({global})";
        result.Add(new RoutingOption("", inheritTitle, "Не переопределять стратегию для этого провайдера"));

        var own = routing?.StrategyFor(provider);
        if (!string.IsNullOrWhiteSpace(own) && Find(own) == null)
            result.Add(new RoutingOption(own, own, "Текущая стратегия, заданная в OmniRoute"));

        foreach (var option in ProviderOptions)
            result.Add(new RoutingOption(option.Value, $"{option.Title} ({option.Value})", option.Description));
        return result;
    }
}