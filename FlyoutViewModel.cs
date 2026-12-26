using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Limity.Models;

namespace Limity;

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class QuotaFormat
{
    public static string Plural(int n, string one, string few, string many)
    {
        int n100 = Math.Abs(n) % 100;
        int n10 = n100 % 10;
        if (n100 >= 11 && n100 <= 14) return many;
        if (n10 == 1) return one;
        if (n10 >= 2 && n10 <= 4) return few;
        return many;
    }

    public static string AccountsCount(int n)
    {
        if (Loc.IsEnglish)
            return $"{n} {(n == 1 ? Loc.T("S_UnitAccountOne") : Loc.T("S_UnitAccountMany"))}";
        return $"{n} {Plural(n, Loc.T("S_UnitAccountOne"), Loc.T("S_UnitAccountFew"), Loc.T("S_UnitAccountMany"))}";
    }

    public static string ProvidersCount(int n)
    {
        if (Loc.IsEnglish)
            return $"{n} {(n == 1 ? Loc.T("S_UnitProviderOne") : Loc.T("S_UnitProviderMany"))}";
        return $"{n} {Plural(n, Loc.T("S_UnitProviderOne"), Loc.T("S_UnitProviderFew"), Loc.T("S_UnitProviderMany"))}";
    }

    public static string Severity(double pct, int lowThreshold, int fullThreshold)
    {
        if (pct < lowThreshold) return "low";
        if (pct < fullThreshold) return "medium";
        return "full";
    }

    public static string FormatCountdown(DateTimeOffset? resetAt, DateTimeOffset now)
    {
        if (!resetAt.HasValue) return "";
        var delta = resetAt.Value - now;
        if (delta <= TimeSpan.Zero) return Loc.F("S_Countdown_Minutes", 0);
        int days = (int)delta.TotalDays;
        int hours = delta.Hours;
        int minutes = delta.Minutes;
        if (days > 0) return Loc.F("S_Countdown_Days", days, hours, minutes);
        if (hours > 0) return Loc.F("S_Countdown_Hours", hours, minutes);
        return Loc.F("S_Countdown_Minutes", Math.Max(1, minutes));
    }

    public static string FormatInterval(int seconds)
    {
        int minutes = Math.Max(1, (int)Math.Round(seconds / 60.0));
        return Loc.F("S_IntervalMinutes", minutes);
    }

    public static string FormatCodexPlan(string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan)) return "Pro";
        var p = plan.Trim();
        if (p.Contains("pro", StringComparison.OrdinalIgnoreCase)) return "Pro";
        if (p.Contains("plus", StringComparison.OrdinalIgnoreCase)) return "Plus";
        if (p.Contains("team", StringComparison.OrdinalIgnoreCase)) return "Team";
        if (p.Contains("free", StringComparison.OrdinalIgnoreCase)) return "Free";
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(p);
    }

    public static string FormatCredits(int n)
    {
        if (Loc.IsEnglish)
            return $"{n} {(n == 1 ? Loc.T("S_UnitResetCreditOne") : Loc.T("S_UnitResetCreditMany"))}";
        return $"{n} {Plural(n, Loc.T("S_UnitResetCreditOne"), Loc.T("S_UnitResetCreditFew"), Loc.T("S_UnitResetCreditMany"))}";
    }

    public static string FormatMoney(double value, bool compactWhole = true)
    {
        bool whole = Math.Abs(value - Math.Round(value)) < 0.005;
        if (whole) return Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
        return value.ToString(compactWhole ? "0.##" : "0.00", CultureInfo.InvariantCulture);
    }

    public static string FormatUsed(QuotaSnapshot q)
    {
        var cur = string.Equals(q.Currency, "USD", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(q.Currency)
            ? "$" : "";
        var post = string.IsNullOrEmpty(cur) && !string.IsNullOrWhiteSpace(q.Currency) ? " " + q.Currency : "";
        var used = $"{cur}{FormatMoney(q.Used, compactWhole: false)}{post}";
        var total = $"{cur}{FormatMoney(q.Total)}{post}";
        return Loc.F("S_Quota_UsedFormat", used, total);
    }

    public static string DescribeAuthError(string? message)
    {
        var text = message ?? "";
        if (text.Contains("manage", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("management token", StringComparison.OrdinalIgnoreCase))
            return Loc.T("S_AuthError_Management");
        if (text.Contains("expired", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("revoked", StringComparison.OrdinalIgnoreCase))
            return Loc.T("S_AuthError_Expired");
        return Loc.T("S_AuthError_Rejected");
    }

    public static string LocalizeQuotaLabel(QuotaSnapshot? q, string provider)
    {
        if (q == null) return Loc.T("S_Quota_DefaultLabel");
        var total = FormatMoney(q.Total);
        var prefix = string.IsNullOrWhiteSpace(q.Currency) || string.Equals(q.Currency, "USD", StringComparison.OrdinalIgnoreCase)
            ? "$" : "";
        var suffix = string.IsNullOrEmpty(prefix) ? " " + q.Currency : "";
        var amount = prefix + total;
        if (provider == "opencode-go")
        {
            var known = q.Key switch
            {
                "session" when total == "12" => Loc.F("S_Quota_OpenCodeSession", amount, suffix),
                "weekly" when total == "30" => Loc.F("S_Quota_OpenCodeWeek", amount, suffix),
                "mcp_monthly" when total == "60" => Loc.F("S_Quota_OpenCodeMonth", amount, suffix),
                _ => null
            };
            if (known != null) return known;
            if (!Loc.IsEnglish)
            {
                var localized = q.Key switch
                {
                    "weekly" => q.DisplayName
                        .Replace("Weekly", Loc.T("S_Quota_ReplaceWeekTitleTo"), StringComparison.OrdinalIgnoreCase)
                        .Replace("week", Loc.T("S_Quota_ReplaceWeekTo"), StringComparison.OrdinalIgnoreCase),
                    "session" => q.DisplayName.Replace("5-hour", Loc.T("S_Quota_Replace5HourTo"), StringComparison.OrdinalIgnoreCase),
                    "mcp_monthly" => q.DisplayName.Replace("month", Loc.T("S_Quota_ReplaceMonthTo"), StringComparison.OrdinalIgnoreCase),
                    _ => null
                };
                if (localized != null) return localized;
            }
            if (!string.IsNullOrWhiteSpace(q.DisplayName)) return q.DisplayName;
        }
        if (provider == "codex" && q.Key == "weekly") return Loc.T("S_Quota_Week");
        if (!string.IsNullOrWhiteSpace(q.DisplayName)) return q.DisplayName;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(q.Key.Replace('_', ' '));
    }
}

public sealed class QuotaWindowVM : ViewModelBase
{
    private readonly QuotaSnapshot? _quota;
    private readonly bool _pendingReset;
    private readonly double _pct;
    private readonly string _severity;
    private readonly bool _showUsed;

    public string Label { get; }
    public Visibility LabelVisibility { get; }
    public bool ShowDivider { get; }
    public Visibility DividerVisibility => ShowDivider ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UsedVisibility => _showUsed ? Visibility.Visible : Visibility.Collapsed;

    public QuotaWindowVM(QuotaSnapshot? q, string provider, bool stopped, bool showLabel, int index, int lowThreshold, int fullThreshold)
    {
        _quota = q;
        Label = QuotaFormat.LocalizeQuotaLabel(q, provider);
        LabelVisibility = showLabel ? Visibility.Visible : Visibility.Collapsed;
        ShowDivider = index > 0;
        if (q != null)
        {
            _pendingReset = q.ResetAt.HasValue && q.ResetAt.Value <= DateTimeOffset.UtcNow;
            _pct = q.RemainingPercentage;
            _severity = stopped ? "stopped" : (_pendingReset ? "muted" : QuotaFormat.Severity(_pct, lowThreshold, fullThreshold));
            _showUsed = !string.IsNullOrWhiteSpace(q.Currency);
        }
        else
        {
            _pendingReset = true;
            _severity = "muted";
        }
    }

    public Visibility LeftVisibility => (_quota != null && !_pendingReset) ? Visibility.Visible : Visibility.Collapsed;
    public double BarPercent => (_quota != null && !_pendingReset) ? _pct : 0;
    public string Severity => _severity;
    public string PercentValueText => (_quota != null && !_pendingReset) ? $"{Math.Round(_pct):0}%" : "—";
    public string UsedText => (_quota == null)
        ? Loc.T("S_Quota_WaitingFirstSync")
        : (_pendingReset ? Loc.T("S_Quota_WaitingUpdate") : QuotaFormat.FormatUsed(_quota));
    public string ResetText
    {
        get
        {
            if (_quota == null) return Loc.T("S_Quota_NoData");
            if (_pendingReset) return Loc.T("S_Quota_ResetPending");
            if (!_quota.ResetAt.HasValue) return Loc.T("S_Quota_ResetTimeUnknown");
            var now = DateTimeOffset.UtcNow;
            if (_quota.ResetAt.Value <= now) return Loc.T("S_Quota_ResetPending");
            return Loc.F("S_Quota_ResetInFormat", QuotaFormat.FormatCountdown(_quota.ResetAt, now));
        }
    }

    public void Tick()
    {
        Raise(nameof(ResetText));
        Raise(nameof(PercentValueText));
        Raise(nameof(BarPercent));
    }
}

public sealed class AccountCardVM : ViewModelBase
{
    public string Id { get; }
    public string Provider { get; }
    public string Title { get; }
    public string Initial { get; }
    public string Tone { get; }
    public string PlanLabel { get; }
    public bool IsStopped { get; }
    public bool IsCompact { get; }
    public int Priority { get; }
    public string PriorityText => Priority > 0 ? $"#{Priority}" : "—";
    public bool ShowPriorityControls { get; set; }
    public bool CanMoveUp { get; set; }
    public bool CanMoveDown { get; set; }
    public string? UpTargetId { get; set; }
    public string? DownTargetId { get; set; }
    public Visibility PriorityVisibility => ShowPriorityControls ? Visibility.Visible : Visibility.Collapsed;
    public string PriorityTooltip { get; set; } = Loc.T("S_Priority_Tooltip");
    public string MoveUpTooltip { get; set; } = Loc.T("S_Priority_MoveUp");
    public string MoveDownTooltip { get; set; } = Loc.T("S_Priority_MoveDown");
    public ObservableCollection<QuotaWindowVM> Windows { get; } = new();
    public Visibility DividerVisibility { get; }
    public ImageSource? IconSource { get; }
    public Visibility IconVisibility => IconSource != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InitialVisibility => IconSource == null ? Visibility.Visible : Visibility.Collapsed;
    public double AvatarOpacity => IsStopped ? 0.55 : 1.0;
    public int Credits { get; }
    public Visibility CreditsVisibility => Credits > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string CreditsText => QuotaFormat.FormatCredits(Credits);

    public AccountCardVM(AccountSnapshot account, int index, AppSettings settings, int lowThreshold, int fullThreshold)
    {
        Id = account.Id;
        Provider = account.Provider;
        Priority = account.Priority;
        Title = settings.DisplayNameFor(account);
        Initial = string.IsNullOrWhiteSpace(Title) ? "?" : char.ToUpperInvariant(Title.Trim()[0]).ToString();
        Tone = (index % 4) switch { 0 => "blue", 1 => "teal", 2 => "violet", _ => "green" };
        IsStopped = !account.IsActive;
        Credits = account.BankedResetCredits;
        DividerVisibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        IconSource = ProviderIcons.ForProvider(account.Provider);

        var providerTitle = ProviderCatalog.Title(account.Provider);
        PlanLabel = IsStopped
            ? Loc.T("S_Plan_Stopped")
            : account.Provider switch
            {
                "codex" => QuotaFormat.FormatCodexPlan(account.Plan),
                "opencode-go" => "OpenCode Go",
                _ => string.IsNullOrWhiteSpace(account.Plan) ? providerTitle : account.Plan!
            };

        var ordered = account.Quotas
            .OrderBy(q => q.Key switch
            {
                "session" => 0,
                "weekly" => 1,
                "mcp_monthly" => 2,
                _ => 9
            })
            .ThenBy(q => q.Key)
            .ToList();
        for (int i = 0; i < ordered.Count; i++)
            Windows.Add(new QuotaWindowVM(ordered[i], account.Provider, IsStopped, ordered.Count > 1, i, lowThreshold, fullThreshold));
        IsCompact = Windows.Count == 1;
    }

    public void Tick()
    {
        foreach (var w in Windows) w.Tick();
    }
}

public sealed class ProviderGroupVM : ViewModelBase
{
    public string ProviderId { get; }
    public string Title { get; }
    public string CountText { get; }
    public RoutingState Routing { get; }
    public bool CanManageRouting { get; }
    public string StrategyLabel { get; }
    public string StrategyTooltip { get; }
    public ObservableCollection<AccountCardVM> Accounts { get; } = new();

    public ProviderGroupVM(ProviderGroupData group, AppSettings settings, int lowThreshold, int fullThreshold, RoutingState routing, bool canManageRouting)
    {
        ProviderId = group.Provider;
        Title = group.Title;
        CountText = QuotaFormat.AccountsCount(group.Accounts.Count);
        Routing = routing;
        CanManageRouting = canManageRouting;
        StrategyLabel = RoutingCatalog.ShortLabel(group.Provider, routing);
        StrategyTooltip = canManageRouting
            ? RoutingCatalog.Tooltip(group.Provider, routing)
            : Loc.T("S_Strategy_ReadOnlyTip");
        for (int i = 0; i < group.Accounts.Count; i++)
            Accounts.Add(new AccountCardVM(group.Accounts[i], i, settings, lowThreshold, fullThreshold));

        bool multiple = Accounts.Count > 1;
        for (int i = 0; i < Accounts.Count; i++)
        {
            var account = Accounts[i];
            account.ShowPriorityControls = multiple;
            account.CanMoveUp = canManageRouting && i > 0;
            account.CanMoveDown = canManageRouting && i < Accounts.Count - 1;
            account.UpTargetId = i > 0 ? Accounts[i - 1].Id : null;
            account.DownTargetId = i < Accounts.Count - 1 ? Accounts[i + 1].Id : null;
            if (!canManageRouting)
            {
                string tip = Loc.T("S_Priority_ReadOnlyTip");
                account.PriorityTooltip = tip;
                account.MoveUpTooltip = tip;
                account.MoveDownTooltip = tip;
            }
        }
    }

    public void Tick()
    {
        foreach (var a in Accounts) a.Tick();
    }
}

public sealed class FlyoutViewModel : ViewModelBase
{
    public ObservableCollection<ProviderGroupVM> ProviderGroups { get; } = new();
    public event Action? ContentRebuilding;

    private string _contentSignature = "";
    private string _statusText = Loc.T("S_Status_Connecting");
    private string _statusKind = "warn";
    private string _updatedText = Loc.F("S_Flyout_UpdatedFormat", Loc.T("S_Flyout_NoData"));
    private string _infoTitle = "";
    private string _infoText = "";
    private string _infoAction = Loc.T("S_Flyout_ActionRetry");
    private string _infoActionKind = "retry";
    private string _infoKind = "warn";
    private Visibility _infoVisibility = Visibility.Collapsed;
    private Visibility _emptyVisibility = Visibility.Collapsed;
    private string _emptyTitle = Loc.T("S_Flyout_EmptyLoadingTitle");
    private string _emptyText = Loc.T("S_Flyout_EmptyLoadingText");
    private string _appTitle = "Limity";
    private bool _isRefreshing;
    private bool _isDark = true;
    private AppState _lastState = new();
    private int _threshold = 20;
    private int _fullThreshold = 50;

    public string AppTitle { get => _appTitle; private set => Set(ref _appTitle, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string StatusKind { get => _statusKind; private set => Set(ref _statusKind, value); }
    public string UpdatedText { get => _updatedText; private set => Set(ref _updatedText, value); }
    public string InfoTitle { get => _infoTitle; private set => Set(ref _infoTitle, value); }
    public string InfoText { get => _infoText; private set => Set(ref _infoText, value); }
    public string InfoAction { get => _infoAction; private set => Set(ref _infoAction, value); }
    public string InfoActionKind { get => _infoActionKind; private set => Set(ref _infoActionKind, value); }
    public string InfoKind { get => _infoKind; private set => Set(ref _infoKind, value); }
    public Visibility InfoVisibility { get => _infoVisibility; private set => Set(ref _infoVisibility, value); }
    public Visibility EmptyVisibility { get => _emptyVisibility; private set => Set(ref _emptyVisibility, value); }
    public string EmptyTitle { get => _emptyTitle; private set => Set(ref _emptyTitle, value); }
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }
    public bool IsRefreshing { get => _isRefreshing; private set => Set(ref _isRefreshing, value); }
    public bool IsDark { get => _isDark; set => Set(ref _isDark, value); }
    public int ContentVersion { get; private set; }

    public void Update(AppState state, AppSettings settings)
    {
        _lastState = state;
        _threshold = settings.LowQuotaThreshold;
        _fullThreshold = settings.FullThresholdPercent;
        IsRefreshing = state.IsRefreshing;
        AppTitle = string.IsNullOrWhiteSpace(settings.AppName) ? "Limity" : settings.AppName.Trim();

        var interval = QuotaFormat.FormatInterval(settings.RefreshIntervalSeconds);
        switch (state.Status)
        {
            case ConnectionStatusKind.Ok:
                StatusKind = "ok";
                StatusText = Loc.F("S_Flyout_StatusConnectedFormat", interval);
                break;
            case ConnectionStatusKind.Offline:
                StatusKind = "warn";
                StatusText = Loc.T("S_Flyout_StatusOffline");
                break;
            case ConnectionStatusKind.AuthError:
                StatusKind = "error";
                StatusText = Loc.T("S_Flyout_StatusAuthError");
                break;
            case ConnectionStatusKind.NotConfigured:
                StatusKind = "error";
                StatusText = Loc.T("S_Flyout_StatusNotConfigured");
                break;
            default:
                StatusKind = "warn";
                StatusText = Loc.T("S_Status_Connecting");
                break;
        }

        switch (state.Status)
        {
            case ConnectionStatusKind.Offline:
                InfoKind = "warn";
                InfoTitle = Loc.T("S_Flyout_InfoOfflineTitle");
                InfoText = state.LastSuccessAt.HasValue
                    ? Loc.F("S_Flyout_InfoOfflineTextWithTime", state.LastSuccessAt.Value)
                    : Loc.T("S_Flyout_InfoOfflineTextNoData");
                InfoAction = Loc.T("S_Flyout_ActionRetry");
                InfoActionKind = "retry";
                InfoVisibility = Visibility.Visible;
                break;
            case ConnectionStatusKind.AuthError:
                InfoKind = "error";
                InfoTitle = Loc.T("S_Flyout_InfoAuthTitle");
                InfoText = QuotaFormat.DescribeAuthError(state.ErrorMessage);
                InfoAction = Loc.T("S_Flyout_ActionSettings");
                InfoActionKind = "settings";
                InfoVisibility = Visibility.Visible;
                break;
            case ConnectionStatusKind.NotConfigured:
                InfoKind = "error";
                InfoTitle = Loc.T("S_Flyout_InfoNotConfiguredTitle");
                InfoText = Loc.T("S_Flyout_InfoNotConfiguredText");
                InfoAction = Loc.T("S_Flyout_ActionSettings");
                InfoActionKind = "settings";
                InfoVisibility = Visibility.Visible;
                break;
            default:
                InfoVisibility = Visibility.Collapsed;
                break;
        }

        if (state.Status == ConnectionStatusKind.Ok && !state.CanManageRouting)
        {
            InfoKind = "warn";
            InfoTitle = Loc.T("S_Flyout_InfoReadOnlyTitle");
            InfoText = Loc.T("S_Flyout_InfoReadOnlyText");
            InfoAction = Loc.T("S_Flyout_ActionSettings");
            InfoActionKind = "settings";
            InfoVisibility = Visibility.Visible;
        }

        var updated = state.LastSuccessAt.HasValue
            ? state.LastSuccessAt.Value.ToString("HH:mm:ss")
            : Loc.T("S_Flyout_NoData");
        UpdatedText = state.Status == ConnectionStatusKind.Offline
            ? Loc.F("S_Flyout_LastUpdatedFormat", updated)
            : Loc.F("S_Flyout_UpdatedFormat", updated);

        var routing = state.Routing ?? new RoutingState();
        var groups = ProviderCatalog.Groups(state, settings, onlyWithQuotaAccounts: true);
        var signature = BuildContentSignature(state, settings, routing, groups);
        if (signature != _contentSignature)
        {
            _contentSignature = signature;
            ContentRebuilding?.Invoke();
            ProviderGroups.Clear();
            foreach (var group in groups)
                ProviderGroups.Add(new ProviderGroupVM(group, settings, _threshold, _fullThreshold, routing, state.CanManageRouting));
            ContentVersion++;
            Raise(nameof(ContentVersion));
        }

        var isEmpty = groups.Count == 0;
        EmptyVisibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty)
        {
            switch (state.Status)
            {
                case ConnectionStatusKind.Loading:
                    EmptyTitle = Loc.T("S_Flyout_EmptyLoadingTitle");
                    EmptyText = Loc.T("S_Flyout_EmptyLoadingText");
                    break;
                case ConnectionStatusKind.NotConfigured:
                    EmptyTitle = Loc.T("S_Flyout_EmptyNotConfiguredTitle");
                    EmptyText = Loc.T("S_Flyout_EmptyNotConfiguredText");
                    break;
                case ConnectionStatusKind.AuthError:
                    EmptyTitle = Loc.T("S_Flyout_EmptyAuthTitle");
                    EmptyText = QuotaFormat.DescribeAuthError(state.ErrorMessage);
                    break;
                case ConnectionStatusKind.Offline:
                    EmptyTitle = Loc.T("S_Flyout_EmptyOfflineTitle");
                    EmptyText = Loc.T("S_Flyout_EmptyOfflineText");
                    break;
                default:
                    EmptyTitle = Loc.T("S_Flyout_EmptyNoAccountsTitle");
                    EmptyText = Loc.T("S_Flyout_EmptyNoAccountsText");
                    break;
            }
        }
    }

    private static string BuildContentSignature(
        AppState state,
        AppSettings settings,
        RoutingState routing,
        List<ProviderGroupData> groups)
    {
        var sb = new StringBuilder();
        sb.Append(Loc.Language).Append('|')
          .Append(state.CanManageRouting ? '1' : '0').Append('|')
          .Append(settings.LowQuotaThreshold).Append('|').Append(settings.FullThresholdPercent).Append('|');
        sb.Append(routing.GlobalFallbackStrategy).Append('|');
        sb.Append(routing.CodexServiceMode).Append('|');
        foreach (var kv in routing.ProviderStrategies.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append(kv.Key).Append('=').Append(kv.Value.FallbackStrategy).Append(':').Append(kv.Value.StickyRoundRobinLimit).Append(';');
        sb.Append('|');
        foreach (var group in groups)
        {
            sb.Append(group.Provider).Append(':').Append(group.Title).Append('[');
            foreach (var account in group.Accounts)
            {
                sb.Append(account.Id).Append(',')
                  .Append(settings.DisplayNameFor(account)).Append(',')
                  .Append(account.Priority).Append(',')
                  .Append(account.IsActive ? '1' : '0').Append(',')
                  .Append(account.Plan ?? "").Append(',')
                  .Append(account.BankedResetCredits).Append('{');
                foreach (var q in account.Quotas.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    sb.Append(q.Key).Append(':')
                      .Append(q.DisplayName).Append(':')
                      .Append(q.Used.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                      .Append(q.Total.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                      .Append(q.RemainingPercentage.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                      .Append(q.ResetAt?.UtcTicks ?? 0).Append(':')
                      .Append(q.Currency ?? "").Append(';');
                }
                sb.Append("};");
            }
            sb.Append("];");
        }
        return sb.ToString();
    }

    public void Tick()
    {
        foreach (var group in ProviderGroups) group.Tick();
    }

    public AppState LastState => _lastState;
    public string CurrentInfoActionKind => InfoActionKind;
}
