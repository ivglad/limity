using Limity.Models;

namespace Limity;

public sealed record RoutingOption(string Value, string Title, string Description);

public static class RoutingCatalog
{
    private static readonly (string Value, string TitleKey, string DescriptionKey)[] OptionKeys =
    [
        ("priority", "S_Route_PriorityTitle", "S_Route_PriorityDesc"),
        ("fill-first", "S_Route_FillFirstTitle", "S_Route_FillFirstDesc"),
        ("round-robin", "S_Route_RoundRobinTitle", "S_Route_RoundRobinDesc"),
        ("p2c", "S_Route_P2CTitle", "S_Route_P2CDesc"),
        ("random", "S_Route_RandomTitle", "S_Route_RandomDesc"),
        ("least-used", "S_Route_LeastUsedTitle", "S_Route_LeastUsedDesc"),
        ("expiry-first", "S_Route_ExpiryFirstTitle", "S_Route_ExpiryFirstDesc")
    ];

    public static RoutingOption[] ProviderOptions =>
        OptionKeys.Select(o => new RoutingOption(o.Value, Loc.T(o.TitleKey), Loc.T(o.DescriptionKey))).ToArray();

    private static RoutingOption? Find(string value) =>
        ProviderOptions.FirstOrDefault(o => string.Equals(o.Value, value, StringComparison.OrdinalIgnoreCase));

    public static string ShortLabel(string provider, RoutingState? routing)
    {
        var own = routing?.StrategyFor(provider);
        if (!string.IsNullOrWhiteSpace(own)) return own;
        var global = routing?.GlobalFallbackStrategy;
        return string.IsNullOrWhiteSpace(global)
            ? Loc.T("S_Route_GlobalOnly")
            : Loc.F("S_Route_GlobalWith", global);
    }

    public static string FullLabel(string provider, RoutingState? routing)
    {
        var own = routing?.StrategyFor(provider);
        if (string.IsNullOrWhiteSpace(own))
        {
            var global = routing?.GlobalFallbackStrategy;
            return string.IsNullOrWhiteSpace(global)
                ? Loc.T("S_Route_InheritLabel")
                : Loc.F("S_Route_InheritLabelWith", global);
        }
        var option = Find(own);
        return option != null ? $"{option.Title} ({own})" : own;
    }

    public static string Tooltip(string provider, RoutingState? routing)
    {
        var own = routing?.StrategyFor(provider);
        if (!string.IsNullOrWhiteSpace(own))
            return Loc.F("S_Route_OwnTooltipFormat", ProviderCatalog.Title(provider), own);
        var global = routing?.GlobalFallbackStrategy;
        return string.IsNullOrWhiteSpace(global)
            ? Loc.T("S_Route_InheritTooltip")
            : Loc.F("S_Route_InheritTooltipWith", global);
    }

    public static List<RoutingOption> MenuOptions(string provider, RoutingState? routing)
    {
        var result = new List<RoutingOption>();
        var global = routing?.GlobalFallbackStrategy;
        var inheritTitle = string.IsNullOrWhiteSpace(global)
            ? Loc.T("S_Route_InheritLabel")
            : Loc.F("S_Route_InheritLabelWith", global);
        result.Add(new RoutingOption("", inheritTitle, Loc.T("S_Route_InheritDesc")));

        var own = routing?.StrategyFor(provider);
        if (!string.IsNullOrWhiteSpace(own) && Find(own) == null)
            result.Add(new RoutingOption(own, own, Loc.T("S_Route_CurrentDesc")));

        foreach (var option in ProviderOptions)
            result.Add(new RoutingOption(option.Value, $"{option.Title} ({option.Value})", option.Description));
        return result;
    }
}
