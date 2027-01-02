using System.Text.Json.Serialization;

namespace Limity.Models;

public sealed class AppSettings
{
    public static readonly int[] RefreshOptions = [60, 300, 600, 1800, 3600];

    public string AppName { get; set; } = "Limity";
    public string ServerUrl { get; set; } = "http://localhost:20128";
    public int RefreshIntervalSeconds { get; set; } = 60;
    public bool LiveRefreshOnOpen { get; set; } = true;
    public int LowQuotaThreshold { get; set; } = 20;
    public int FullThresholdPercent { get; set; } = 50;
    public bool LowQuotaAlert { get; set; } = true;
    public bool ResetNotifications { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public string Language { get; set; } = "ru"; // ru | en
    public string FontFamily { get; set; } = ""; // empty = default UI font
    public int FontSizePercent { get; set; } = 100;
    public string Theme { get; set; } = "system"; // system | dark | light
    public bool ShowTaskbarStrip { get; set; } = true;
    public bool ShowTrayIcon { get; set; } = true;
    public string StripPosition { get; set; } = "auto"; // auto | left | right
    public bool ShowStoppedAccounts { get; set; } = true;
    public string ColorLow { get; set; } = "";
    public string ColorMedium { get; set; } = "";
    public string ColorFull { get; set; } = "";
    public string ColorStopped { get; set; } = "";
    public List<string> HiddenAccounts { get; set; } = new();
    public Dictionary<string, string> AccountAliases { get; set; } = new();

    public bool IsHidden(string accountId) => HiddenAccounts.Contains(accountId);

    public bool IsVisible(AccountSnapshot account) =>
        !HiddenAccounts.Contains(account.Id) && (account.IsActive || ShowStoppedAccounts);

    public string DisplayNameFor(AccountSnapshot account)
    {
        if (AccountAliases.TryGetValue(account.Id, out var alias) && !string.IsNullOrWhiteSpace(alias))
            return alias.Trim();
        return account.DisplayName;
    }

    public string DisplayNameFor(string accountId, string fallback)
    {
        if (AccountAliases.TryGetValue(accountId, out var alias) && !string.IsNullOrWhiteSpace(alias))
            return alias.Trim();
        return fallback;
    }
}

public sealed class QuotaSnapshot
{
    public string Key { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public double Used { get; set; }
    public double Total { get; set; }
    public double RemainingPercentage { get; set; }
    public double? Remaining { get; set; }
    public DateTimeOffset? ResetAt { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public string? Currency { get; set; }
    public bool Unlimited { get; set; }
}

public sealed class AccountSnapshot
{
    public string Id { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Plan { get; set; }
    public List<QuotaSnapshot> Quotas { get; set; } = new();
    public int BankedResetCredits { get; set; }
    public int Priority { get; set; }
    public DateTimeOffset? FetchedAt { get; set; }
    public DateTimeOffset? TokenExpiresAt { get; set; }
    public string? Source { get; set; }
    public string? Error { get; set; }
    public bool LimitReached { get; set; }
    public bool HasCredits { get; set; }
    public bool IsActive { get; set; } = true;

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Email) ? Name : Email;
}

public sealed class ProviderRoutingOverride
{
    public string? FallbackStrategy { get; set; }
    public int? StickyRoundRobinLimit { get; set; }
}

public sealed class RoutingState
{
    public string? CodexServiceMode { get; set; }
    public string GlobalFallbackStrategy { get; set; } = "";
    public int? GlobalStickyRoundRobinLimit { get; set; }
    public Dictionary<string, ProviderRoutingOverride> ProviderStrategies { get; set; } = new();
    public long Revision { get; set; }

    public string? StrategyFor(string provider) =>
        ProviderStrategies.TryGetValue(provider, out var value) ? value.FallbackStrategy : null;
}

public sealed record AccountMoveRequest(string Provider, string AccountId, string TargetAccountId, bool MoveAbove);

public sealed class PersistedCache
{
    public DateTimeOffset SavedAt { get; set; }
    public List<AccountSnapshot> Accounts { get; set; } = new();
    public RoutingState? Routing { get; set; }
}

public enum ConnectionStatusKind
{
    Ok,
    Offline,
    AuthError,
    NotConfigured,
    Loading
}

public sealed class AppState
{
    public List<AccountSnapshot> Accounts { get; set; } = new();
    public DateTimeOffset? LastSuccessAt { get; set; }
    public ConnectionStatusKind Status { get; set; } = ConnectionStatusKind.Loading;
    public string? ErrorMessage { get; set; }
    public bool IsRefreshing { get; set; }
    public string? ServerVersion { get; set; }
    public RoutingState Routing { get; set; } = new();
    public bool CanManageRouting { get; set; } = true;
    public string? TokenScope { get; set; }
}

public sealed class TokenAccessInfo
{
    public bool ViaAccessToken { get; set; }
    public string? Scope { get; set; }
    public bool CanManageRouting =>
        !ViaAccessToken || string.Equals(Scope, "admin", StringComparison.OrdinalIgnoreCase);
}
