using System.Net;
using Limity.Models;

namespace Limity.Services;

public sealed class QuotaService
{
    private readonly SettingsStore _store;
    private readonly OmniRouteClient _client = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppSettings _settings;
    private DateTimeOffset _lastLiveAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastConnectionsRefresh = DateTimeOffset.MinValue;
    private readonly Dictionary<string, AccountSnapshot> _snapshots = new();
    private RoutingState _routing = new();
    private bool _canManageRouting = true;
    private string? _tokenScope;

    public AppState State { get; private set; } = new();
    public event Action<AppState>? StateChanged;

    public QuotaService(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        ReloadConfig();
    }

    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        ReloadConfig();
    }

    public void ReloadConfig()
    {
        _client.Configure(_settings.ServerUrl, CredentialStore.GetToken());
    }

    public void LoadCache()
    {
        var cache = _store.LoadCache();
        if (cache == null) return;
        _routing = cache.Routing ?? new RoutingState();
        State = new AppState
        {
            Accounts = cache.Accounts ?? new(),
            LastSuccessAt = cache.SavedAt,
            Status = ConnectionStatusKind.Loading,
            Routing = _routing,
        };
        foreach (var a in State.Accounts) _snapshots[a.Id] = a;
        Log.Info($"Loaded local cache: {State.Accounts.Count} accounts, saved {cache.SavedAt:u}");
    }

    /// <summary>Cheap metadata refresh: account enabled state, names and token expiry.</summary>
    public async Task RefreshConnectionsAsync(bool force = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(CredentialStore.GetToken())) return;
        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastConnectionsRefresh < TimeSpan.FromSeconds(10)) return;
        if (!await _gate.WaitAsync(0, ct)) return;
        try
        {
            _client.Configure(_settings.ServerUrl, CredentialStore.GetToken());
            var connections = await _client.GetConnectionsAsync(ct);
            _lastConnectionsRefresh = now;
            bool changed = false;
            var ordered = new List<AccountSnapshot>();
            foreach (var c in connections
                         .OrderBy(c => ProviderCatalog.Order(c.Provider))
                         .ThenBy(c => ProviderCatalog.Title(c.Provider))
                         .ThenBy(c => c.Priority > 0 ? c.Priority : int.MaxValue)
                         .ThenBy(c => c.DisplayName))
            {
                if (!_snapshots.TryGetValue(c.Id, out var snap))
                {
                    snap = NewEmpty(c);
                    _snapshots[c.Id] = snap;
                    changed = true;
                }
                if (snap.IsActive != c.IsActive) { snap.IsActive = c.IsActive; changed = true; }
                if (snap.Name != c.Name) { snap.Name = c.Name; changed = true; }
                if (snap.Email != c.Email) { snap.Email = c.Email; changed = true; }
                if (snap.TokenExpiresAt != c.TokenExpiresAt) { snap.TokenExpiresAt = c.TokenExpiresAt; changed = true; }
                if (snap.Priority != c.Priority) { snap.Priority = c.Priority; changed = true; }
                ordered.Add(snap);
            }
            try
            {
                var routing = await _client.GetRoutingStateAsync(ct);
                if (!SameRouting(routing, _routing))
                {
                    _routing = routing;
                    State.Routing = routing;
                    changed = true;
                }
            }
            catch (OmniRouteAuthException) { }
            catch (Exception ex)
            {
                Log.Error("Routing settings refresh failed", ex);
            }
            if (await RefreshAccessInfoAsync(ct)) changed = true;
            if (State.Accounts.Count != ordered.Count ||
                !State.Accounts.Select(a => a.Id).SequenceEqual(ordered.Select(a => a.Id)))
                changed = true;
            if (!changed) return;
            State.Accounts = ordered;
            _store.SaveCache(new PersistedCache { SavedAt = State.LastSuccessAt ?? DateTimeOffset.Now, Accounts = ordered, Routing = _routing });
            RaiseChanged();
        }
        catch (OmniRouteAuthException) { }
        catch (Exception ex)
        {
            Log.Error("Connections refresh failed", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RefreshAsync(bool live, bool userInitiated = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(CredentialStore.GetToken()))
        {
            State.Status = ConnectionStatusKind.NotConfigured;
            State.ErrorMessage = "Access token is not configured";
            State.IsRefreshing = false;
            RaiseChanged();
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        bool doLive = live;
        if (live && !userInitiated && now - _lastLiveAttempt < TimeSpan.FromMinutes(5))
        {
            Log.Info("Live refresh skipped (cooldown)");
            doLive = false;
        }

        if (!await _gate.WaitAsync(0, ct))
        {
            Log.Info("Refresh skipped (already running)");
            return false;
        }

        try
        {
            _client.Configure(_settings.ServerUrl, CredentialStore.GetToken());
            bool showBusy = userInitiated || (doLive && State.Status == ConnectionStatusKind.Loading);
            if (showBusy)
            {
                State.IsRefreshing = true;
                RaiseChanged();
            }

            var connections = await _client.GetConnectionsAsync(ct);
            var byId = connections.ToDictionary(c => c.Id, c => c);
            var visible = connections
                .OrderBy(c => ProviderCatalog.Order(c.Provider))
                .ThenBy(c => ProviderCatalog.Title(c.Provider))
                .ThenBy(c => c.Priority > 0 ? c.Priority : int.MaxValue)
                .ThenBy(c => c.DisplayName)
                .ToList();
            var cached = await _client.GetCachedLimitsAsync(byId, ct);

            try
            {
                var routing = await _client.GetRoutingStateAsync(ct);
                _routing = routing;
            }
            catch (OmniRouteAuthException) { throw; }
            catch (Exception ex)
            {
                Log.Error("Routing settings fetch failed", ex);
            }
            await RefreshAccessInfoAsync(ct);

            var merged = new Dictionary<string, AccountSnapshot>();
            foreach (var c in visible)
            {
                AccountSnapshot? prev = _snapshots.TryGetValue(c.Id, out var p) ? p : null;
                cached.TryGetValue(c.Id, out var fresh);
                AccountSnapshot chosen;
                if (fresh != null && (prev?.FetchedAt == null || fresh.FetchedAt == null || fresh.FetchedAt >= prev.FetchedAt))
                    chosen = fresh;
                else if (prev != null)
                    chosen = Clone(prev);
                else
                    chosen = fresh ?? NewEmpty(c);
                chosen.Name = c.Name;
                chosen.Email = c.Email;
                chosen.TokenExpiresAt = c.TokenExpiresAt;
                chosen.IsActive = c.IsActive;
                chosen.Priority = c.Priority;
                merged[c.Id] = chosen;
            }

            if (doLive)
            {
                _lastLiveAttempt = now;
                // Every active connection may report quota windows, including providers
                // the app has never seen before. Hidden accounts are refreshed too so
                // that unhiding one does not require a second round-trip.
                var targets = visible.Where(c => c.IsActive).ToList();
                using var semaphore = new SemaphoreSlim(4);
                var results = await Task.WhenAll(targets.Select(async c =>
                {
                    await semaphore.WaitAsync(ct);
                    try
                    {
                        var snap = await _client.GetLiveUsageAsync(c, ct);
                        return (conn: c, snap, error: (string?)null);
                    }
                    catch (OmniRouteAuthException) { throw; }
                    catch (Exception ex)
                    {
                        Log.Error($"Live fetch failed for {c.Provider}/{c.DisplayName}", ex);
                        return (conn: c, snap: (AccountSnapshot?)null, error: ex.Message);
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }));

                foreach (var r in results)
                {
                    if (r.snap != null)
                    {
                        r.snap.IsActive = r.conn.IsActive;
                        r.snap.Priority = r.conn.Priority;
                        merged[r.conn.Id] = r.snap;
                    }
                    else if (merged.TryGetValue(r.conn.Id, out var fallback))
                    {
                        fallback.Error = r.error;
                    }
                }
            }

            _snapshots.Clear();
            foreach (var kv in merged) _snapshots[kv.Key] = kv.Value;
            ApplyState(visible, _snapshots, now);
            return true;
        }
        catch (OmniRouteAuthException ex)
        {
            Log.Error("Authentication error", ex);
            State.Status = ConnectionStatusKind.AuthError;
            State.ErrorMessage = ex.Message;
            State.IsRefreshing = false;
            RaiseChanged();
            return false;
        }
        catch (OperationCanceledException)
        {
            State.IsRefreshing = false;
            RaiseChanged();
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Refresh failed", ex);
            State.Status = State.Status == ConnectionStatusKind.AuthError
                ? ConnectionStatusKind.AuthError
                : ConnectionStatusKind.Offline;
            State.ErrorMessage = ex.Message;
            State.IsRefreshing = false;
            RaiseChanged();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task SetProviderStrategyAsync(string provider, string strategy, CancellationToken ct = default) =>
        UpdateRoutingAsync(() => _client.SetProviderStrategyAsync(provider, strategy, ct), ct);

    public Task SetCodexFastModeAsync(bool enabled, CancellationToken ct = default) =>
        UpdateRoutingAsync(() =>
        {
            if (!State.CanManageRouting)
                throw new OmniRouteException("Codex fast mode requires management access");
            return _client.SetCodexFastModeAsync(enabled, ct);
        }, ct);

    private async Task UpdateRoutingAsync(Func<Task<RoutingState>> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _client.Configure(_settings.ServerUrl, CredentialStore.GetToken());
            var routing = await update();
            _routing = routing;
            State.Routing = routing;
            SaveCache();
            RaiseChanged();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MoveAccountAsync(AccountMoveRequest request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = State.Accounts
                .Where(a => a.Provider == request.Provider)
                .OrderBy(ProviderCatalog.PriorityKey)
                .ThenBy(a => a.DisplayName)
                .ToList();
            int from = all.FindIndex(a => a.Id == request.AccountId);
            if (from < 0 || request.AccountId == request.TargetAccountId) return;
            var moving = all[from];
            all.RemoveAt(from);
            int targetIndex = all.FindIndex(a => a.Id == request.TargetAccountId);
            if (targetIndex < 0) return;
            int insertAt = request.MoveAbove ? targetIndex : targetIndex + 1;
            all.Insert(insertAt, moving);

            if (all.Select((a, i) => a.Priority == i + 1).All(ok => ok)) return;

            _client.Configure(_settings.ServerUrl, CredentialStore.GetToken());
            var updates = new List<(AccountSnapshot Account, int Priority)>();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Priority != i + 1)
                    updates.Add((all[i], i + 1));
            }
            foreach (var update in updates)
                await _client.UpdateConnectionPriorityAsync(update.Account.Id, update.Priority, ct);
            foreach (var update in updates)
                update.Account.Priority = update.Priority;
            State.Accounts = ProviderCatalog.Order(State.Accounts).ToList();
            SaveCache();
            RaiseChanged();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAccountActiveAsync(string accountId, bool active, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var account = State.Accounts.FirstOrDefault(a => a.Id == accountId);
            if (account == null || account.IsActive == active) return;
            _client.Configure(_settings.ServerUrl, CredentialStore.GetToken());
            await _client.UpdateConnectionActiveAsync(accountId, active, ct);
            account.IsActive = active;
            if (_snapshots.TryGetValue(accountId, out var snap)) snap.IsActive = active;
            State.Accounts = ProviderCatalog.Order(State.Accounts).ToList();
            SaveCache();
            RaiseChanged();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SaveCache()
    {
        _store.SaveCache(new PersistedCache
        {
            SavedAt = State.LastSuccessAt ?? DateTimeOffset.Now,
            Accounts = State.Accounts,
            Routing = _routing,
        });
    }

    private async Task<bool> RefreshAccessInfoAsync(CancellationToken ct)
    {
        try
        {
            var info = await _client.GetTokenAccessAsync(ct);
            bool canManage = info.CanManageRouting;
            string? scope = info.ViaAccessToken ? info.Scope : null;
            bool changed = false;
            if (_canManageRouting != canManage) { _canManageRouting = canManage; changed = true; }
            if (_tokenScope != scope) { _tokenScope = scope; changed = true; }
            if (State.CanManageRouting != _canManageRouting) { State.CanManageRouting = _canManageRouting; changed = true; }
            if (State.TokenScope != _tokenScope) { State.TokenScope = _tokenScope; changed = true; }
            return changed;
        }
        catch (OmniRouteAuthException) { }
        catch (OmniRouteException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        catch (Exception ex)
        {
            Log.Error("Token access check failed", ex);
        }
        return false;
    }

    private static bool SameRouting(RoutingState a, RoutingState b)
    {
        if (a.CodexServiceMode != b.CodexServiceMode) return false;
        if (!string.Equals(a.GlobalFallbackStrategy, b.GlobalFallbackStrategy, StringComparison.Ordinal)) return false;
        if (a.GlobalStickyRoundRobinLimit != b.GlobalStickyRoundRobinLimit) return false;
        if (a.ProviderStrategies.Count != b.ProviderStrategies.Count) return false;
        foreach (var kv in a.ProviderStrategies)
        {
            if (!b.ProviderStrategies.TryGetValue(kv.Key, out var other)) return false;
            if (!string.Equals(kv.Value.FallbackStrategy, other.FallbackStrategy, StringComparison.Ordinal)) return false;
            if (kv.Value.StickyRoundRobinLimit != other.StickyRoundRobinLimit) return false;
        }
        return true;
    }

    private void ApplyState(List<ConnectionInfo> visible, Dictionary<string, AccountSnapshot> map, DateTimeOffset now)
    {
        var ordered = visible
            .OrderBy(c => ProviderCatalog.Order(c.Provider))
            .ThenBy(c => ProviderCatalog.Title(c.Provider))
            .ThenBy(c => c.Priority > 0 ? c.Priority : int.MaxValue)
            .ThenBy(c => c.DisplayName)
            .Select(c => map.TryGetValue(c.Id, out var s) ? s : NewEmpty(c))
            .ToList();
        State = new AppState
        {
            Accounts = ordered,
            LastSuccessAt = DateTimeOffset.Now,
            Status = ConnectionStatusKind.Ok,
            ErrorMessage = null,
            IsRefreshing = false,
            Routing = _routing,
            CanManageRouting = _canManageRouting,
            TokenScope = _tokenScope,
        };
        _store.SaveCache(new PersistedCache { SavedAt = DateTimeOffset.Now, Accounts = ordered, Routing = _routing });
        RaiseChanged();
    }

    private void RaiseChanged() => StateChanged?.Invoke(State);

    private static AccountSnapshot NewEmpty(ConnectionInfo c) => new()
    {
        Id = c.Id, Provider = c.Provider, Name = c.Name, Email = c.Email,
        Plan = c.Plan, TokenExpiresAt = c.TokenExpiresAt, FetchedAt = null, IsActive = c.IsActive,
        Priority = c.Priority
    };

    private static AccountSnapshot Clone(AccountSnapshot a) => new()
    {
        Id = a.Id, Provider = a.Provider, Name = a.Name, Email = a.Email, Plan = a.Plan,
        Quotas = a.Quotas.Select(q => new QuotaSnapshot
        {
            Key = q.Key, DisplayName = q.DisplayName, Used = q.Used, Total = q.Total,
            RemainingPercentage = q.RemainingPercentage, Remaining = q.Remaining,
            ResetAt = q.ResetAt, ObservedAt = q.ObservedAt, Currency = q.Currency, Unlimited = q.Unlimited
        }).ToList(),
        BankedResetCredits = a.BankedResetCredits, FetchedAt = a.FetchedAt,
        TokenExpiresAt = a.TokenExpiresAt, Source = a.Source, Error = a.Error,
        LimitReached = a.LimitReached, HasCredits = a.HasCredits, IsActive = a.IsActive,
        Priority = a.Priority
    };
}
