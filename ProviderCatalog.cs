using Limity.Models;

namespace Limity;

public sealed record ProviderGroupData(
    string Provider,
    string Title,
    string ShortTitle,
    List<AccountSnapshot> Accounts);

public static class ProviderCatalog
{
    public static string Title(string provider) => provider switch
    {
        "codex" => "OpenAI Codex",
        "opencode-go" => "OpenCode Go",
        "venice-web" => "Venice Web",
        "nvidia" => "NVIDIA",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo
            .ToTitleCase((provider ?? "").Replace('-', ' ').Replace('_', ' ').Trim())
    };

    public static string ShortTitle(string provider) => provider switch
    {
        "codex" => "Codex",
        "opencode-go" => "Go",
        "venice-web" => "Venice",
        "nvidia" => "NVIDIA",
        _ => Title(provider)
    };

    public static int Order(string provider) => provider switch
    {
        "codex" => 0,
        "opencode-go" => 1,
        _ => 2
    };

    public static List<ProviderGroupData> Groups(
        AppState state,
        AppSettings settings,
        bool onlyWithQuotaAccounts = false)
    {
        IEnumerable<AccountSnapshot> accounts = Order(state.Accounts.Where(settings.IsVisible));
        if (onlyWithQuotaAccounts) accounts = accounts.Where(a => a.Quotas.Count > 0);

        return accounts
            .GroupBy(a => string.IsNullOrWhiteSpace(a.Provider) ? "unknown" : a.Provider)
            .OrderBy(g => Order(g.Key))
            .ThenBy(g => Title(g.Key))
            .Select(g => new ProviderGroupData(g.Key, Title(g.Key), ShortTitle(g.Key), g.ToList()))
            .ToList();
    }

    public static IOrderedEnumerable<AccountSnapshot> Order(IEnumerable<AccountSnapshot> accounts) =>
        accounts
            .OrderBy(a => Order(a.Provider))
            .ThenBy(a => Title(a.Provider))
            .ThenBy(PriorityKey)
            .ThenBy(a => a.DisplayName);

    public static int PriorityKey(AccountSnapshot account) =>
        account.Priority > 0 ? account.Priority : int.MaxValue;
}
