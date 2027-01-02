using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Limity.Models;
using Limity.Services;
using Limity.Views;

namespace Limity;

public partial class App : Application
{
    private bool _savingCodexFastMode;
    private Mutex? _mutex;
    private readonly SettingsStore _store = new();
    private AppSettings _settings = new();
    private ThemeManager _theme = null!;
    private QuotaService _quota = null!;
    private TrayIconService _tray = null!;
    private StripWindow? _strip;
    private int? _lastLeftWidgetRight, _lastTrayLeft;
    private (IntPtr Handle, int Left, int Top, int Width, int Height) _lastTaskbar;
    private FlyoutWindow? _flyout;
    private SettingsWindow? _settingsWindow;
    private ContextMenuWindow? _menu;
    private DispatcherTimer? _pollTimer;
    private DispatcherTimer? _stripTimer;
    private bool _exiting;
    private bool _refreshingOnOpen;
    private bool _pollBusy;
    private bool _showFlyoutAfterStartup;
    private bool _showSettingsAfterStartup;
    private bool _showMenuAfterStartup;
    private DateTime _lastFlyoutHideAt = DateTime.MinValue;
    private Native.WinEventDelegate? _winEventDelegate;
    private IntPtr _winEventHook = IntPtr.Zero;
    private readonly Dictionary<string, (double pct, DateTimeOffset? resetAt)> _alertState = new();
    private bool _alertBaselineReady;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Provisioning mode: Limity.exe --set-token-file <path>
        int idx = Array.IndexOf(e.Args, "--set-token-file");
        if (idx >= 0 && idx + 1 < e.Args.Length)
        {
            try
            {
                var token = File.ReadAllText(e.Args[idx + 1]).Trim();
                if (!string.IsNullOrWhiteSpace(token))
                {
                    bool ok = CredentialStore.SetToken(token);
                    Log.Info(ok ? "Access token stored in Credential Manager" : "Failed to store token");
                    var s = _store.Load();
                    _store.Save(s);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Token provisioning failed", ex);
            }
            Shutdown(0);
            return;
        }

        _mutex = new Mutex(true, @"Local\Limity.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Log.Info("Another instance is already running; exiting");
            Shutdown(0);
            return;
        }

        _showFlyoutAfterStartup = e.Args.Contains("--show-flyout", StringComparer.OrdinalIgnoreCase);
        _showSettingsAfterStartup = e.Args.Contains("--show-settings", StringComparer.OrdinalIgnoreCase);
        _showMenuAfterStartup = e.Args.Contains("--show-menu", StringComparer.OrdinalIgnoreCase);
        Log.Info("Starting Limity");

        _settings = _store.Load();
        Loc.SetLanguage(_settings.Language);
        UiFont.Apply(_settings);
        _theme = new ThemeManager();
        _theme.Apply(_settings.Theme, raiseEvent: false);
        _theme.ApplyPalette(_settings);
        _theme.ThemeChanged += OnThemeChanged;

        if (_settings.StartWithWindows) Autostart.SetEnabled(true);
        else if (Autostart.IsEnabled() && !_settings.StartWithWindows) Autostart.SetEnabled(false);

        _quota = new QuotaService(_store, _settings);
        _quota.LoadCache();
        _quota.StateChanged += OnStateChanged;

        _tray = new TrayIconService();
        _tray.LeftClick += OnTrayLeftClick;
        _tray.RightClick += OnTrayRightClick;

        InitializeStrip();

        _flyout = new FlyoutWindow();
        _flyout.ApplyTheme(_theme.IsDark);
        _flyout.RefreshRequested += () => _ = RefreshLiveAsync(userInitiated: true);
        _flyout.RetryRequested += () => _ = RefreshLiveAsync(userInitiated: true);
        _flyout.SettingsRequested += OpenSettings;
        _flyout.DashboardRequested += () => OpenDashboard(null);
        _flyout.ProviderRequested += OpenDashboard;
        _flyout.StrategyChangeRequested += (provider, strategy) => _ = ApplyStrategyAsync(provider, strategy);
        _flyout.CodexFastModeChangeRequested = ApplyCodexFastModeAsync;
        _flyout.PriorityMoveRequested += request => _ = ApplyMoveAsync(request);
        _flyout.VisibilityChanged += OnFlyoutVisibilityChanged;

        _flyout.Title = string.IsNullOrWhiteSpace(_settings.AppName) ? "Limity" : _settings.AppName;
        ProviderIcons.Changed += () => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(RefreshQuotaViews));
        _ = ProviderIcons.RefreshFromServerAsync(_settings.ServerUrl);
        _flyout.ViewModel.Update(_quota.State, _settings);
        OnStateChanged(_quota.State);
        _flyout.WarmUp();

        UpdateStripPosition();

        _pollTimer = new DispatcherTimer();
        SetPollInterval();
        _pollTimer.Tick += async (_, _) => await PollTickAsync();
        _pollTimer.Start();

        _stripTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _stripTimer.Tick += (_, _) => UpdateStripPosition();
        _stripTimer.Start();

        // React to fullscreen transitions without waiting for the layout timer.
        _winEventDelegate = OnForegroundChanged;
        _winEventHook = Native.SetWinEventHook(
            Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventDelegate, 0, 0, Native.WINEVENT_OUTOFCONTEXT);

        _ = StartupRefreshAsync();
    }

    private void InitializeStrip()
    {
        var strip = new StripWindow();
        strip.LeftClick += OnStripLeftClick;
        strip.RightClick += OnStripRightClick;
        strip.LayoutChanged += UpdateStripPosition;
        strip.HoverChanged += () => { if (_strip?.IsMouseOver == true) _ = _quota.RefreshConnectionsAsync(); };
        strip.ApplyTheme(_theme.SystemDark);
        strip.UpdateState(_quota.State, _settings);
        _strip = strip;
    }

    private void OnForegroundChanged(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!_exiting) Dispatcher.BeginInvoke(new Action(UpdateStripPosition));
    }

    private async Task StartupRefreshAsync()
    {
        try
        {
            await _quota.RefreshAsync(live: true, userInitiated: true);
            if (_showFlyoutAfterStartup || _showSettingsAfterStartup || _showMenuAfterStartup)
            {
                await Task.Delay(350);
                if (_showFlyoutAfterStartup) ShowFlyoutFromStrip();
                if (_showSettingsAfterStartup) OpenSettings();
                if (_showMenuAfterStartup) ShowContextMenu();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Startup refresh failed", ex);
        }
    }

    private void SetPollInterval()
    {
        if (_pollTimer != null)
            _pollTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.RefreshIntervalSeconds, 10, 3600));
    }

    private async Task PollTickAsync()
    {
        if (_exiting || _pollBusy) return;
        _pollBusy = true;
        try { await _quota.RefreshAsync(live: false, userInitiated: false); }
        catch (Exception ex) { Log.Error("Poll failed", ex); }
        finally { _pollBusy = false; }
    }

    private async Task RefreshLiveAsync(bool userInitiated)
    {
        if (_exiting) return;
        try { await _quota.RefreshAsync(live: true, userInitiated: userInitiated); }
        catch (Exception ex) { Log.Error("Live refresh failed", ex); }
    }

    private async Task RefreshOnOpenDeferredAsync()
    {
        if (_refreshingOnOpen) return;
        _refreshingOnOpen = true;
        try
        {
            // Let the flyout finish its first layout frame so cached data appears smoothly.
            await Task.Delay(220);
            if (_exiting || _flyout?.IsVisible != true) return;
            if (_settings.LiveRefreshOnOpen)
                await _quota.RefreshAsync(live: true, userInitiated: false);
            else
                await _quota.RefreshConnectionsAsync(force: false);
        }
        catch (Exception ex) { Log.Error("Open refresh failed", ex); }
        finally { _refreshingOnOpen = false; }
    }

    private void OnStateChanged(AppState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnStateChanged(state));
            return;
        }
        _tray.Update(state, _settings, _theme.SystemDark);
        _strip?.UpdateState(state, _settings);
        _flyout?.ViewModel.Update(state, _settings);
        _settingsWindow?.UpdateStatus(state, _settings);
        if (state.Status == ConnectionStatusKind.Ok) CheckAlerts(state);
    }

    private void CheckAlerts(AppState state)
    {
        var now = DateTimeOffset.UtcNow;
        var next = new Dictionary<string, (double pct, DateTimeOffset? resetAt)>();
        var messages = new List<(string text, System.Windows.Forms.ToolTipIcon icon)>();
        foreach (var a in state.Accounts)
        {
            if (!a.IsActive || _settings.IsHidden(a.Id)) continue;
            var displayName = _settings.DisplayNameFor(a);
            foreach (var q in a.Quotas)
            {
                var key = a.Id + ":" + q.Key;
                var resetDue = q.ResetAt.HasValue && q.ResetAt.Value <= now;
                var pct = q.RemainingPercentage;
                next[key] = (pct, q.ResetAt);
                if (!_alertBaselineReady || resetDue) continue;
                if (_alertState.TryGetValue(key, out var prev))
                {
                    var quotaName = q.Key switch
                    {
                        "weekly" => Loc.T("S_QuotaName_Weekly"),
                        "session" => Loc.T("S_QuotaName_Session"),
                        "mcp_monthly" => Loc.T("S_QuotaName_Monthly"),
                        _ => QuotaFormat.LocalizeQuotaLabel(q, a.Provider)
                    };
                    if (_settings.ResetNotifications && prev.resetAt.HasValue && q.ResetAt.HasValue &&
                        q.ResetAt.Value > prev.resetAt.Value && q.ResetAt.Value > now &&
                        (q.ResetAt.Value - prev.resetAt.Value) > TimeSpan.FromHours(1))
                    {
                        messages.Add((Loc.F("S_Alert_QuotaReset", displayName, quotaName, (int)Math.Round(pct)), System.Windows.Forms.ToolTipIcon.Info));
                    }
                    if (_settings.LowQuotaAlert && prev.pct >= _settings.LowQuotaThreshold && pct < _settings.LowQuotaThreshold)
                    {
                        messages.Add((Loc.F("S_Alert_LowQuota", displayName, quotaName, (int)Math.Round(pct)), System.Windows.Forms.ToolTipIcon.Warning));
                    }
                }
            }
        }
        _alertState.Clear();
        foreach (var kv in next) _alertState[kv.Key] = kv.Value;
        _alertBaselineReady = true;
        foreach (var m in messages.Take(2))
            _tray.ShowBalloon(string.IsNullOrWhiteSpace(_settings.AppName) ? "Limity" : _settings.AppName, m.text, m.icon);
    }

    private void OnThemeChanged(bool dark)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => OnThemeChanged(dark)); return; }
        _theme.ApplyPalette(_settings);
        _flyout?.ApplyTheme(dark);
        _settingsWindow?.ApplyTheme(dark);
        _strip?.ApplyTheme(_theme.SystemDark);
        _tray.Update(_quota.State, _settings, _theme.SystemDark);
    }

    private void RefreshQuotaViews()
    {
        if (_flyout != null) _flyout.Title = string.IsNullOrWhiteSpace(_settings.AppName) ? "Limity" : _settings.AppName;
        _strip?.UpdateState(_quota.State, _settings);
        _flyout?.ViewModel.Update(_quota.State, _settings);
        _tray.Update(_quota.State, _settings, _theme.SystemDark);
    }

    // ---------- Strip positioning ----------
    private bool _stripPositionErrorLogged;

    private void UpdateStripPosition()
    {
        try
        {
            UpdateStripPositionCore();
            _stripPositionErrorLogged = false;
        }
        catch (Exception ex)
        {
            // Taskbar can still be initializing during sign-in; keep retrying from the timer.
            if (!_stripPositionErrorLogged)
            {
                _stripPositionErrorLogged = true;
                Log.Error("Strip positioning failed; will retry", ex);
            }
        }
    }

    private void UpdateStripPositionCore()
    {
        if (_exiting || _strip == null) return;
        if (!_settings.ShowTaskbarStrip)
        {
            _strip.Hide();
            return;
        }
        if (TaskbarLocator.IsFullscreenAppActive())
        {
            _strip.Hide();
            if (_flyout?.IsVisible == true) _flyout.Hide();
            return;
        }
        var layout = TaskbarLocator.GetLayout(_strip.Handle);
        if (layout == null)
        {
            _strip.Hide();
            return;
        }
        double dpi = Native.GetDpiForWindow(layout.Handle);
        double scale = dpi <= 0 ? 1.0 : dpi / 96.0;
        int widthPx = (int)Math.Round(_strip.Width * scale);
        int heightPx = (int)Math.Round(_strip.Height * scale);
        var taskbar = (layout.Handle, layout.Left, layout.Top, layout.Width, layout.Height);
        if (taskbar != _lastTaskbar)
        {
            _lastTaskbar = taskbar;
            _lastLeftWidgetRight = null;
            _lastTrayLeft = null;
        }
        if (layout.LeftWidgetRight.HasValue) _lastLeftWidgetRight = layout.LeftWidgetRight;
        if (layout.TrayLeft.HasValue) _lastTrayLeft = layout.TrayLeft;
        int? widgetRight = layout.LeftWidgetRight ?? _lastLeftWidgetRight;
        int? trayLeft = layout.TrayLeft ?? _lastTrayLeft;
        int x;
        string mode = _settings.StripPosition;
        bool rightSide = mode == "right" || (mode == "auto" && !widgetRight.HasValue && !layout.Centered);
        if (rightSide)
        {
            int tray = trayLeft ?? layout.Right;
            x = tray - widthPx - (int)Math.Round(2 * scale);
        }
        else if (widgetRight.HasValue)
        {
            x = widgetRight.Value + (int)Math.Round(6 * scale);
        }
        else
        {
            x = layout.Left + (int)Math.Round(4 * scale);
        }
        int y = layout.Top + (layout.Height - heightPx) / 2;
        _strip.PositionAt(layout.Handle, x, y, widthPx, heightPx);
    }

    private Rect GetStripAnchorPx()
    {
        if (_strip != null && _strip.IsVisible)
        {
            var r = _strip.GetAnchorRectPx();
            var lay = TaskbarLocator.GetLayout();
            if (!r.IsEmpty && r.Width > 0)
            {
                if (lay != null) return new Rect(r.Left, lay.Top, r.Width, lay.Height);
                return r;
            }
        }
        var layout = TaskbarLocator.GetLayout();
        if (layout != null)
            return new Rect(layout.Left + 210, layout.Top, 183, layout.Height);
        return new Rect(40, 900, 180, 36);
    }

    private Rect GetTrayAnchorPx()
    {
        var layout = TaskbarLocator.GetLayout();
        double dpi = layout == null ? 96 : Native.GetDpiForWindow(layout.Handle);
        double scale = dpi <= 0 ? 1 : dpi / 96.0;
        if (layout != null)
        {
            int right = layout.Right - (int)Math.Round(12 * scale);
            return new Rect(right - 48, layout.Top, 48, layout.Height);
        }
        var wa = SystemParameters.WorkArea;
        return new Rect(wa.Right - 60, wa.Bottom - 48, 48, 48);
    }

    // ---------- Flyout ----------
    private void ShowFlyoutFromStrip()
    {
        if (_flyout == null) return;
        _flyout.ShowAt(GetStripAnchorPx(), rightAligned: false);
    }

    private void OnStripLeftClick()
    {
        if (_flyout == null) return;
        if (_flyout.IsVisible)
        {
            _flyout.Hide();
            return;
        }
        // The click that dismisses the flyout may also land on the strip; don't reopen immediately.
        if ((DateTime.UtcNow - _lastFlyoutHideAt).TotalMilliseconds < 280) return;
        _flyout.ShowAt(GetStripAnchorPx(), rightAligned: false);
    }

    private void OnTrayLeftClick()
    {
        if (_flyout == null) return;
        if (_flyout.IsVisible)
        {
            _flyout.Hide();
            return;
        }
        if ((DateTime.UtcNow - _lastFlyoutHideAt).TotalMilliseconds < 280) return;
        _ = _quota.RefreshConnectionsAsync(force: true);
        _flyout.ShowAt(GetTrayAnchorPx(), rightAligned: true);
    }

    private void OnFlyoutVisibilityChanged()
    {
        bool visible = _flyout?.IsVisible == true;
        if (!visible)
        {
            _lastFlyoutHideAt = DateTime.UtcNow;
            _strip?.SetActive(false);
        }
        else
        {
            _strip?.SetActive(true);
            _ = RefreshOnOpenDeferredAsync();
        }
    }

    private void ShowContextMenu()
    {
        try
        {
            _menu?.Close();
            var state = _quota.State;
            var visibleCount = state.Accounts.Count(a => _settings.IsVisible(a));
            string sub = state.Status switch
            {
                ConnectionStatusKind.Ok => Loc.F("S_Context_ConnectedFormat", QuotaFormat.AccountsCount(visibleCount)),
                ConnectionStatusKind.Offline => Loc.T("S_Status_Offline"),
                ConnectionStatusKind.AuthError => Loc.T("S_Status_AuthError"),
                ConnectionStatusKind.NotConfigured => Loc.T("S_Status_NotConfigured"),
                _ => Loc.T("S_Status_Connecting")
            };
            var appName = string.IsNullOrWhiteSpace(_settings.AppName) ? "Limity" : _settings.AppName.Trim();
            var menu = new ContextMenuWindow(appName, sub, Autostart.IsEnabled() || _settings.StartWithWindows, _theme.IsDark);
            menu.RefreshRequested += () => _ = RefreshLiveAsync(userInitiated: true);
            menu.DashboardRequested += () => OpenDashboard(null);
            menu.SettingsRequested += OpenSettings;
            menu.StartupToggleRequested += ToggleStartup;
            menu.QuitRequested += ExitApp;
            menu.Closed += (_, _) => { if (ReferenceEquals(_menu, menu)) _menu = null; };
            _menu = menu;
            menu.Show();
            menu.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Context menu failed", ex);
        }
    }

    private void ToggleStartup()
    {
        _settings.StartWithWindows = !_settings.StartWithWindows;
        Autostart.SetEnabled(_settings.StartWithWindows);
        _store.Save(_settings);
        if (_settingsWindow != null)
        {
            _settingsWindow.Close();
            _settingsWindow = null;
        }
    }

    private void OnStripRightClick() => ShowContextMenu();
    private void OnTrayRightClick() => ShowContextMenu();

    // ---------- Settings ----------
    private void OpenSettings()
    {
        _ = _quota.RefreshConnectionsAsync(force: true);
        _flyout?.Hide();
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }
        var win = new SettingsWindow(_settings, _quota.State, _theme.IsDark);
        win.Changed += OnSettingsChanged;
        win.StrategyChangeRequested += (provider, strategy) => _ = ApplyStrategyAsync(provider, strategy);
        win.CodexFastModeChangeRequested = ApplyCodexFastModeAsync;
        win.PriorityMoveRequested += request => _ = ApplyMoveAsync(request);
        win.AccountActiveChangeRequested += (accountId, active) => _ = ApplyAccountActiveAsync(accountId, active);
        win.TestConnectionRequested = async () => { await _quota.RefreshAsync(live: true, userInitiated: true); };
        win.Closed += (_, _) => { if (ReferenceEquals(_settingsWindow, win)) _settingsWindow = null; };
        _settingsWindow = win;
        win.Show();
        win.Activate();
    }

    private void OnSettingsChanged(SettingsChange change)
    {
        _store.Save(_settings);
        _quota.UpdateSettings(_settings);

        if (change.HasFlag(SettingsChange.Language))
        {
            Loc.SetLanguage(_settings.Language);
            RefreshLocalization();
        }
        if (change.HasFlag(SettingsChange.Font))
        {
            UiFont.Apply(_settings);
            RefreshAppearance();
        }
        if (change.HasFlag(SettingsChange.Theme))
        {
            _theme.Apply(_settings.Theme);
        }
        if (change.HasFlag(SettingsChange.Refresh))
        {
            SetPollInterval();
            RefreshQuotaViews();
        }
        if (change.HasFlag(SettingsChange.Notifications) || change.HasFlag(SettingsChange.Accounts) || change.HasFlag(SettingsChange.Title))
        {
            RefreshQuotaViews();
        }
        if (change.HasFlag(SettingsChange.Palette))
        {
            _theme.ApplyPalette(_settings);
            RefreshQuotaViews();
        }
        if (change.HasFlag(SettingsChange.ServerUrl) || change.HasFlag(SettingsChange.Token))
        {
            _ = ProviderIcons.RefreshFromServerAsync(_settings.ServerUrl);
            _ = RefreshLiveAsync(userInitiated: true);
        }
        if (change.HasFlag(SettingsChange.Startup))
        {
            Autostart.SetEnabled(_settings.StartWithWindows);
        }
        if (change.HasFlag(SettingsChange.Strip))
        {
            if (_settings.ShowTaskbarStrip)
            {
                UpdateStripPosition();
            }
            else
            {
                _strip?.Hide();
                _flyout?.Hide();
            }
        }
        if (change.HasFlag(SettingsChange.Tray))
        {
            _tray.Update(_quota.State, _settings, _theme.SystemDark);
        }
    }

    private void RefreshAppearance()
    {
        _settingsWindow?.ApplyFontSettings();
        _flyout?.ApplyFontSettings();
        _strip?.UpdateState(_quota.State, _settings);
        if (_settings.ShowTaskbarStrip) UpdateStripPosition();
    }

    private void RefreshLocalization()
    {
        _settingsWindow?.ApplyLanguage();
        _menu?.Close();
        if (_flyout != null)
        {
            _flyout.Title = string.IsNullOrWhiteSpace(_settings.AppName) ? "Limity" : _settings.AppName;
            _flyout.ViewModel.Update(_quota.State, _settings);
        }
        _strip?.UpdateState(_quota.State, _settings);
        _tray.Update(_quota.State, _settings, _theme.SystemDark);
    }

    private async Task ApplyStrategyAsync(string provider, string strategy)
    {
        try
        {
            await _quota.SetProviderStrategyAsync(provider, strategy);
        }
        catch (OmniRouteAuthException ex) when (ex.IsScopeInsufficient)
        {
            Log.Error($"Routing strategy update failed for {provider}", ex);
            NotifyRoutingError(ScopeMessage(ex));
            _ = _quota.RefreshConnectionsAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Error($"Routing strategy update failed for {provider}", ex);
            NotifyRoutingError(Loc.T("S_Error_StrategyFailed"));
        }
    }

    private async Task ApplyCodexFastModeAsync(bool enabled)
    {
        if (_savingCodexFastMode) return;
        _savingCodexFastMode = true;
        try
        {
            await _quota.SetCodexFastModeAsync(enabled);
        }
        catch (OmniRouteAuthException ex) when (ex.IsScopeInsufficient)
        {
            Log.Error("Codex fast mode update failed", ex);
            NotifyRoutingError(ScopeMessage(ex));
            _ = _quota.RefreshConnectionsAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Error("Codex fast mode update failed", ex);
            NotifyRoutingError(Loc.T("S_Error_CodexFastModeFailed"));
        }
        finally
        {
            _savingCodexFastMode = false;
        }
    }

    private async Task ApplyMoveAsync(AccountMoveRequest request)
    {
        try
        {
            await _quota.MoveAccountAsync(request);
        }
        catch (OmniRouteAuthException ex) when (ex.IsScopeInsufficient)
        {
            Log.Error("Account priority update failed", ex);
            NotifyRoutingError(ScopeMessage(ex));
            _ = _quota.RefreshConnectionsAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Error("Account priority update failed", ex);
            NotifyRoutingError(Loc.T("S_Error_PriorityFailed"));
            _ = _quota.RefreshConnectionsAsync(force: true);
        }
    }

    private async Task ApplyAccountActiveAsync(string accountId, bool active)
    {
        try
        {
            await _quota.SetAccountActiveAsync(accountId, active);
        }
        catch (OmniRouteAuthException ex) when (ex.IsScopeInsufficient)
        {
            Log.Error("Account active state update failed", ex);
            NotifyRoutingError(ScopeMessage(ex));
            _ = _quota.RefreshConnectionsAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Error("Account active state update failed", ex);
            NotifyRoutingError(Loc.T(active ? "S_Error_EnableFailed" : "S_Error_DisableFailed"));
            _ = _quota.RefreshConnectionsAsync(force: true);
        }
    }

    private static string ScopeMessage(OmniRouteAuthException ex)
    {
        string need = string.IsNullOrWhiteSpace(ex.RequiredScope) ? "admin" : ex.RequiredScope!;
        string have = string.IsNullOrWhiteSpace(ex.HaveScope) ? "" : Loc.F("S_ScopeCurrentSuffix", ex.HaveScope);
        return Loc.F("S_ScopeRequiredFormat", need, have);
    }

    private void NotifyRoutingError(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => NotifyRoutingError(message));
            return;
        }
        var appName = string.IsNullOrWhiteSpace(_settings.AppName) ? "Limity" : _settings.AppName.Trim();
        _tray.ShowBalloon(appName, message, System.Windows.Forms.ToolTipIcon.Warning);
    }

    private void OpenDashboard(string? provider)
    {
        try
        {
            var url = _settings.ServerUrl.TrimEnd('/') + "/dashboard/quota";
            if (!string.IsNullOrWhiteSpace(provider))
                url += "?provider=" + Uri.EscapeDataString(provider);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Open dashboard failed", ex);
        }
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { _pollTimer?.Stop(); _stripTimer?.Stop(); } catch { }
        try
        {
            if (_winEventHook != IntPtr.Zero) { Native.UnhookWinEvent(_winEventHook); _winEventHook = IntPtr.Zero; }
        }
        catch { }
        try { _flyout?.Hide(); } catch { }
        try { _strip?.Hide(); } catch { }
        try { _menu?.Close(); } catch { }
        try { _settingsWindow?.Close(); } catch { }
        try { _flyout?.Close(); } catch { }
        try { _tray.Dispose(); } catch { }
        try { _theme.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _tray?.Dispose(); } catch { }
        try { _theme?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
