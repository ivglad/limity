using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Limity.Models;
using Limity.Services;
using Forms = System.Windows.Forms;

namespace Limity.Views;

[Flags]
public enum SettingsChange
{
    None = 0,
    ServerUrl = 1,
    Token = 2,
    Refresh = 4,
    Theme = 8,
    Strip = 16,
    Startup = 32,
    Notifications = 64,
    Accounts = 128,
    Palette = 256,
    Title = 512,
    Language = 1024,
    Font = 2048,
    Tray = 4096
}

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool _loading;
    private bool _isDark = true;
    private string _accountsSignature = "";
    private bool _buildingAccounts;
    private RoutingState _routing = new();
    private bool _canManageRouting = true;
    private AppState? _lastState;
    private FontChoice? _defaultFontChoice;

    public event Action<SettingsChange>? Changed;
    public event Action<string, string>? StrategyChangeRequested;
    public Func<bool, Task>? CodexFastModeChangeRequested;
    public event Action<AccountMoveRequest>? PriorityMoveRequested;
    public event Action<string, bool>? AccountActiveChangeRequested;
    public Func<Task>? TestConnectionRequested;

    public SettingsWindow(AppSettings settings, AppState state, bool isDark)
    {
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        Height = Math.Min(Height, Math.Max(MinHeight, work.Height - 32));
        Width = Math.Min(Width, Math.Max(MinWidth, work.Width - 32));
        _settings = settings;
        _isDark = isDark;
        SourceInitialized += (_, _) => WindowEffects.ApplyBackdrop(this, isDark, BackdropKind.Acrylic);
        LoadFromSettings();
        UpdateStatus(state, settings);
    }

    public void ApplyLanguage()
    {
        _loading = true;
        _accountsSignature = "";
        Title = Loc.F("S_SettingsWindowTitleFormat", _settings.AppName);
        SetRadio("language", _settings.Language);
        LoadFontChoices();
        UpdateFontSizeControls();
        RefreshValueText.Text = Loc.F("S_Settings_RefreshEveryFormat",
            QuotaFormat.FormatInterval(_settings.RefreshIntervalSeconds));
        UpdateRangeAndSwatches();
        if (_lastState != null) UpdateStatus(_lastState, _settings);
        _loading = false;
    }

    public void ApplyFontSettings()
    {
        double extentBefore = MainScroll?.ScrollableHeight ?? 0;
        double offsetBefore = MainScroll?.VerticalOffset ?? 0;
        double bottomDistance = Math.Max(0, extentBefore - offsetBefore);
        bool keepBottom = extentBefore > 0 && bottomDistance < 8;
        _accountsSignature = "";
        if (_lastState != null) UpdateStatus(_lastState, _settings);
        UpdateFontSizeControls();
        if (MainScroll != null)
        {
            MainScroll.UpdateLayout();
            if (keepBottom) MainScroll.ScrollToEnd();
            else if (bottomDistance < 120)
                MainScroll.ScrollToVerticalOffset(Math.Max(0, MainScroll.ScrollableHeight - bottomDistance));
        }
    }

    public void ApplyTheme(bool dark)
    {
        _isDark = dark;
        WindowEffects.ApplyBackdrop(this, dark, BackdropKind.Acrylic);
        UpdateRangeAndSwatches();
    }

    private void LoadFromSettings()
    {
        _loading = true;
        UrlBox.Text = _settings.ServerUrl;
        TokenBox.Password = CredentialStore.GetToken() ?? "";
        AppNameBox.Text = _settings.AppName;
        HeroTitle.Text = _settings.AppName;
        Title = Loc.F("S_SettingsWindowTitleFormat", _settings.AppName);
        SetRadio("language", _settings.Language);
        _settings.FontSizePercent = UiFont.NormalizePercent(_settings.FontSizePercent);
        LoadFontChoices();
        UpdateFontSizeControls();
        LiveRefreshToggle.IsChecked = _settings.LiveRefreshOnOpen;
        StripToggle.IsChecked = _settings.ShowTaskbarStrip;
        TrayToggle.IsChecked = _settings.ShowTrayIcon;
        LowAlertToggle.IsChecked = _settings.LowQuotaAlert;
        ResetNotifyToggle.IsChecked = _settings.ResetNotifications;
        StartupToggle.IsChecked = _settings.StartWithWindows;
        ShowStoppedToggle.IsChecked = _settings.ShowStoppedAccounts;
        SetRadio("strip", _settings.StripPosition);
        SetRadio("theme", _settings.Theme);

        int idx = Array.IndexOf(AppSettings.RefreshOptions, _settings.RefreshIntervalSeconds);
        if (idx < 0) idx = 0;
        RefreshSlider.Value = idx;
        RefreshValueText.Text = Loc.F("S_Settings_RefreshEveryFormat",
            QuotaFormat.FormatInterval(_settings.RefreshIntervalSeconds));
        UpdateRangeAndSwatches();
        _loading = false;
    }

    private void LoadFontChoices()
    {
        FontCombo.Items.Clear();
        _defaultFontChoice = new FontChoice { Name = Loc.T("S_Settings_FontDefault"), Value = "" };
        FontCombo.Items.Add(_defaultFontChoice);
        foreach (var name in UiFont.InstalledFamilies)
            FontCombo.Items.Add(new FontChoice { Name = name, Value = name });

        string current = UiFont.NormalizeFamilyName(_settings.FontFamily);
        FontChoice selected = _defaultFontChoice;
        if (!string.IsNullOrEmpty(current))
        {
            selected = FontCombo.Items.OfType<FontChoice>()
                .FirstOrDefault(c => string.Equals(c.Value, current, StringComparison.OrdinalIgnoreCase))
                ?? _defaultFontChoice;
        }
        FontCombo.SelectedItem = selected;
    }

    private void UpdateFontSizeControls()
    {
        if (FontSizeText == null) return;
        FontSizeText.Text = $"{_settings.FontSizePercent}%";
        FontDecreaseButton.IsEnabled = _settings.FontSizePercent > UiFont.MinPercent;
        FontIncreaseButton.IsEnabled = _settings.FontSizePercent < UiFont.MaxPercent;
    }

    private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FontCombo.SelectedItem is not FontChoice choice) return;
        if (_settings.FontFamily == choice.Value) return;
        _settings.FontFamily = choice.Value;
        Changed?.Invoke(SettingsChange.Font);
    }

    private void FontDecrease_Click(object sender, RoutedEventArgs e) => ChangeFontSize(-UiFont.StepPercent);
    private void FontIncrease_Click(object sender, RoutedEventArgs e) => ChangeFontSize(UiFont.StepPercent);

    private void ChangeFontSize(int delta)
    {
        int next = Math.Clamp(_settings.FontSizePercent + delta, UiFont.MinPercent, UiFont.MaxPercent);
        if (next == _settings.FontSizePercent) return;
        _settings.FontSizePercent = next;
        UpdateFontSizeControls();
        Changed?.Invoke(SettingsChange.Font);
    }

    private void UpdateRangeAndSwatches()
    {
        if (LowThresholdBox == null) return;
        LowThresholdBox.Text = _settings.LowQuotaThreshold.ToString();
        FullThresholdBox.Text = _settings.FullThresholdPercent.ToString();
        MediumRangeText.Text = Loc.F("S_Settings_MediumRangeFormat", _settings.LowQuotaThreshold, _settings.FullThresholdPercent);
        LowColorButton.Background = new SolidColorBrush(QuotaColors.Resolve(_settings, "low", _isDark));
        MediumColorButton.Background = new SolidColorBrush(QuotaColors.Resolve(_settings, "medium", _isDark));
        FullColorButton.Background = new SolidColorBrush(QuotaColors.Resolve(_settings, "full", _isDark));
        StoppedColorButton.Background = new SolidColorBrush(QuotaColors.Resolve(_settings, "stopped", _isDark));
        LowColorButton.ToolTip = Loc.F("S_Settings_ColorLowTooltipFormat", QuotaColors.EffectiveHex(_settings, "low", _isDark));
        MediumColorButton.ToolTip = Loc.F("S_Settings_ColorMediumTooltipFormat", QuotaColors.EffectiveHex(_settings, "medium", _isDark));
        FullColorButton.ToolTip = Loc.F("S_Settings_ColorFullTooltipFormat", QuotaColors.EffectiveHex(_settings, "full", _isDark));
        StoppedColorButton.ToolTip = Loc.F("S_Settings_ColorStoppedTooltipFormat", QuotaColors.EffectiveHex(_settings, "stopped", _isDark));
    }

    private void SetRadio(string group, string tag)
    {
        foreach (var rb in FindLogicalChildren<RadioButton>(this))
        {
            if (rb.GroupName == group && string.Equals(rb.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                rb.IsChecked = true;
                return;
            }
        }
    }

    private void CommitUrl()
    {
        var text = (UrlBox.Text ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(text)) { UrlBox.Text = _settings.ServerUrl; return; }
        if (text != _settings.ServerUrl)
        {
            _settings.ServerUrl = text;
            Changed?.Invoke(SettingsChange.ServerUrl);
        }
        UrlBox.Text = text;
    }

    private void CommitToken()
    {
        var current = CredentialStore.GetToken() ?? "";
        var text = TokenBox.Password ?? "";
        if (text == current) return;
        if (string.IsNullOrWhiteSpace(text)) return;
        CredentialStore.SetToken(text.Trim());
        Changed?.Invoke(SettingsChange.Token);
    }

    private void CommitAppName()
    {
        var text = (AppNameBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text)) text = "Limity";
        if (text.Length > 40) text = text[..40].Trim();
        AppNameBox.Text = text;
        if (text == _settings.AppName) return;
        _settings.AppName = text;
        HeroTitle.Text = text;
        Title = Loc.F("S_SettingsWindowTitleFormat", text);
        Changed?.Invoke(SettingsChange.Title);
    }

    private void AppNameBox_LostFocus(object sender, RoutedEventArgs e) => CommitAppName();
    private void AppNameBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitAppName(); e.Handled = true; } }

    private void UrlBox_LostFocus(object sender, RoutedEventArgs e) => CommitUrl();
    private void TokenBox_LostFocus(object sender, RoutedEventArgs e) => CommitToken();

    private void UrlBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitUrl(); e.Handled = true; } }
    private void TokenBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { CommitToken(); e.Handled = true; } }

    private void ThresholdBox_LostFocus(object sender, RoutedEventArgs e) => CommitThresholds(sender);
    private void ThresholdBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitThresholds(sender); e.Handled = true; }
    }

    private void CommitThresholds(object sender)
    {
        if (_loading) return;
        bool fullEdited = ReferenceEquals(sender, FullThresholdBox);
        if (!int.TryParse((LowThresholdBox.Text ?? "").Trim().Replace("%", ""), out var low)) low = _settings.LowQuotaThreshold;
        if (!int.TryParse((FullThresholdBox.Text ?? "").Trim().Replace("%", ""), out var full)) full = _settings.FullThresholdPercent;
        if (fullEdited)
        {
            full = Math.Clamp(full, 2, 100);
            low = Math.Clamp(low, 1, full - 1);
        }
        else
        {
            low = Math.Clamp(low, 1, 99);
            full = Math.Clamp(full, low + 1, 100);
        }
        bool changed = low != _settings.LowQuotaThreshold || full != _settings.FullThresholdPercent;
        _settings.LowQuotaThreshold = low;
        _settings.FullThresholdPercent = full;
        UpdateRangeAndSwatches();
        if (changed) Changed?.Invoke(SettingsChange.Palette);
    }

    private void RefreshSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RefreshValueText == null) return;
        int idx = Math.Clamp((int)Math.Round(e.NewValue), 0, AppSettings.RefreshOptions.Length - 1);
        int sec = AppSettings.RefreshOptions[idx];
        RefreshValueText.Text = Loc.F("S_Settings_RefreshEveryFormat", QuotaFormat.FormatInterval(sec));
        if (_loading) return;
        if (_settings.RefreshIntervalSeconds != sec)
        {
            _settings.RefreshIntervalSeconds = sec;
            Changed?.Invoke(SettingsChange.Refresh);
        }
    }

    private void StripRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton rb)
        {
            var tag = rb.Tag?.ToString() ?? "auto";
            if (_settings.StripPosition != tag)
            {
                _settings.StripPosition = tag;
                Changed?.Invoke(SettingsChange.Strip);
            }
        }
    }

    private void LanguageRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton rb)
        {
            var tag = Loc.Normalize(rb.Tag?.ToString());
            if (_settings.Language != tag)
            {
                _settings.Language = tag;
                Changed?.Invoke(SettingsChange.Language);
            }
        }
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton rb)
        {
            var tag = rb.Tag?.ToString() ?? "system";
            if (_settings.Theme != tag)
            {
                _settings.Theme = tag;
                Changed?.Invoke(SettingsChange.Theme);
            }
        }
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (ReferenceEquals(sender, LiveRefreshToggle))
        {
            _settings.LiveRefreshOnOpen = LiveRefreshToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Refresh);
        }
        else if (ReferenceEquals(sender, StripToggle))
        {
            _settings.ShowTaskbarStrip = StripToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Strip);
        }
        else if (ReferenceEquals(sender, TrayToggle))
        {
            _settings.ShowTrayIcon = TrayToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Tray);
        }
        else if (ReferenceEquals(sender, LowAlertToggle))
        {
            _settings.LowQuotaAlert = LowAlertToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Notifications);
        }
        else if (ReferenceEquals(sender, ResetNotifyToggle))
        {
            _settings.ResetNotifications = ResetNotifyToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Notifications);
        }
        else if (ReferenceEquals(sender, StartupToggle))
        {
            _settings.StartWithWindows = StartupToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Startup);
        }
        else if (ReferenceEquals(sender, ShowStoppedToggle))
        {
            _settings.ShowStoppedAccounts = ShowStoppedToggle.IsChecked == true;
            Changed?.Invoke(SettingsChange.Accounts);
        }
    }

    private void PickColor(string severity, Action<string> apply)
    {
        var current = QuotaColors.Resolve(_settings, severity, _isDark);
        using var dlg = new Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B)
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK)
        {
            var hex = QuotaColors.ToHex(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
            apply(hex);
            UpdateRangeAndSwatches();
            Changed?.Invoke(SettingsChange.Palette);
        }
    }

    private void LowColor_Click(object sender, RoutedEventArgs e) => PickColor("low", hex => _settings.ColorLow = hex);
    private void MediumColor_Click(object sender, RoutedEventArgs e) => PickColor("medium", hex => _settings.ColorMedium = hex);
    private void FullColor_Click(object sender, RoutedEventArgs e) => PickColor("full", hex => _settings.ColorFull = hex);
    private void StoppedColor_Click(object sender, RoutedEventArgs e) => PickColor("stopped", hex => _settings.ColorStopped = hex);

    private void ResetColors_Click(object sender, RoutedEventArgs e)
    {
        _settings.ColorLow = "";
        _settings.ColorMedium = "";
        _settings.ColorFull = "";
        _settings.ColorStopped = "";
        UpdateRangeAndSwatches();
        Changed?.Invoke(SettingsChange.Palette);
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        CommitUrl();
        CommitToken();
        if (TestConnectionRequested == null) return;
        TestButton.IsEnabled = false;
        TestButton.Content = Loc.T("S_Settings_Testing");
        try
        {
            await TestConnectionRequested();
        }
        catch { }
        TestButton.IsEnabled = true;
        TestButton.Content = Loc.T("S_Settings_TestConnection");
    }

    public void UpdateStatus(AppState state, AppSettings settings)
    {
        _lastState = state;
        string pill;
        string desc;
        string dotKey;
        string descKey;
        var accountCount = state.Accounts.Count;
        var providerCount = state.Accounts.Where(a => a.Quotas.Count > 0).Select(a => a.Provider).Distinct().Count();
        switch (state.Status)
        {
            case ConnectionStatusKind.Ok:
                pill = Loc.T("S_Status_Connected");
                dotKey = "SuccessText";
                descKey = "SuccessText";
                var checkedAt = state.LastSuccessAt.HasValue
                    ? state.LastSuccessAt.Value.ToString("HH:mm:ss")
                    : Loc.T("S_Settings_JustNow");
                desc = Loc.F("S_Settings_StatusOkFormat", accountCount, providerCount, checkedAt);
                break;
            case ConnectionStatusKind.Offline:
                pill = Loc.T("S_Status_Offline");
                dotKey = "Amber";
                descKey = "Amber";
                desc = Loc.T("S_Settings_OfflineDesc");
                break;
            case ConnectionStatusKind.AuthError:
                pill = Loc.T("S_Status_AuthError");
                dotKey = "Red";
                descKey = "Red";
                desc = QuotaFormat.DescribeAuthError(state.ErrorMessage);
                break;
            case ConnectionStatusKind.NotConfigured:
                pill = Loc.T("S_Status_NotConfigured");
                dotKey = "Red";
                descKey = "Red";
                desc = Loc.T("S_Settings_NotConfiguredDesc");
                break;
            default:
                pill = Loc.T("S_Status_Connecting");
                dotKey = "TextTertiary";
                descKey = "TextTertiary";
                desc = Loc.T("S_Settings_CheckingConnection");
                break;
        }
        StatusPillText.Text = pill;
        StatusPillDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotKey);
        StatusDesc.Text = desc;
        StatusDesc.SetResourceReference(TextBlock.ForegroundProperty, descKey);
        if (state.Status == ConnectionStatusKind.Ok)
        {
            StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessText");
            StatusPillText.FontWeight = FontWeights.SemiBold;
            StatusPillBorder.SetResourceReference(Border.BackgroundProperty, "ConnectedPillBg");
            StatusPillBorder.SetResourceReference(Border.BorderBrushProperty, "ConnectedPillBorder");
        }
        else
        {
            StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            StatusPillText.FontWeight = FontWeights.Normal;
            StatusPillBorder.SetResourceReference(Border.BackgroundProperty, "CardBg");
            StatusPillBorder.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        }
        if (!state.IsRefreshing)
        {
            TestButton.IsEnabled = true;
            TestButton.Content = Loc.T("S_Settings_TestConnection");
        }
        else
        {
            TestButton.IsEnabled = false;
            TestButton.Content = Loc.T("S_Settings_Testing");
        }
        _routing = state.Routing ?? new RoutingState();
        _canManageRouting = state.CanManageRouting;
        if (_canManageRouting)
        {
            RoutingWarning.Visibility = Visibility.Collapsed;
        }
        else
        {
            string scope = string.IsNullOrWhiteSpace(state.TokenScope)
                ? ""
                : Loc.F("S_Settings_RoutingWarningScopeSuffix", state.TokenScope);
            RoutingWarningText.Text = Loc.F("S_Settings_RoutingWarningScopeFormat", scope);
            RoutingWarning.Visibility = Visibility.Visible;
        }
        RebuildAccountsIfNeeded(state, settings);
    }

    private void RebuildAccountsIfNeeded(AppState state, AppSettings settings)
    {
        var accounts = ProviderCatalog.Order(state.Accounts).ToList();
        var routing = state.Routing ?? new RoutingState();
        _routing = routing;
        var sig = BuildAccountsSignature(accounts, routing, _canManageRouting);
        if (sig == _accountsSignature && (AccountsPanel.Children.Count > 0 || accounts.Count == 0)) return;
        _accountsSignature = sig;

        _buildingAccounts = true;
        AccountsPanel.Children.Clear();
        AccountsEmpty.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (accounts.Count == 0)
        {
            _buildingAccounts = false;
            return;
        }

        bool firstGroup = true;
        int avatarIndex = 0;
        foreach (var group in accounts.GroupBy(a => string.IsNullOrWhiteSpace(a.Provider) ? "unknown" : a.Provider))
        {
            var provider = group.Key;
            var list = group.ToList();
            if (!firstGroup) AccountsPanel.Children.Add(CreateDivider());
            AccountsPanel.Children.Add(BuildProviderHeader(provider, list.Count, routing));
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) AccountsPanel.Children.Add(CreateDivider());
                AccountsPanel.Children.Add(BuildAccountRow(
                    list[i],
                    settings,
                    list.Count > 1,
                    i > 0 ? list[i - 1].Id : null,
                    i < list.Count - 1 ? list[i + 1].Id : null,
                    avatarIndex++));
            }
            firstGroup = false;
        }
        _buildingAccounts = false;
    }

    private static string BuildAccountsSignature(List<AccountSnapshot> accounts, RoutingState routing, bool canManageRouting)
    {
        var accountPart = string.Join("|", accounts.Select(a =>
            $"{a.Id}:{a.Provider}:{a.DisplayName}:{a.IsActive}:{a.Priority}"));
        var routePart = Loc.Language + "|" + (canManageRouting ? "1" : "0") + routing.GlobalFallbackStrategy + "#" + string.Join(";", routing.ProviderStrategies
            .OrderBy(kv => kv.Key)
            .Select(kv => $"{kv.Key}={kv.Value.FallbackStrategy}:{kv.Value.StickyRoundRobinLimit}"));
        return accountPart + "||" + routePart + "|" + routing.CodexServiceMode;
    }

    private static Border CreateDivider() =>
        new() { Height = 1, Background = (Brush)Application.Current.FindResource("Divider") };

    private FrameworkElement BuildProviderHeader(string provider, int accountCount, RoutingState routing)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new TextBlock
        {
            FontSize = UiFont.Size(12.5),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        left.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        left.Inlines.Add(new Run(ProviderCatalog.Title(provider)) { FontWeight = FontWeights.SemiBold });
        var countText = new Run("  " + QuotaFormat.AccountsCount(accountCount))
        {
            FontSize = UiFont.Size(11.5)
        };
        countText.SetResourceReference(TextElement.ForegroundProperty, "TextTertiary");
        left.Inlines.Add(countText);
        grid.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock
        {
            Text = Loc.T("S_Provider_StrategyLabel"),
            FontSize = UiFont.Size(11.5),
            Foreground = (Brush)FindResource("TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        var button = new Button
        {
            Style = (Style)FindResource("AppSelectButtonStyle"),
            Focusable = false,
            IsEnabled = _canManageRouting,
            ToolTip = _canManageRouting
                ? RoutingCatalog.Tooltip(provider, routing)
                : Loc.T("S_Strategy_ReadOnlyTip"),
            MinWidth = 190
        };
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock
        {
            Text = RoutingCatalog.FullLabel(provider, routing),
            FontSize = UiFont.Size(11.5),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "InputText");
        content.Children.Add(label);
        var chevron = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = UiFont.Size(8),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 1, 0, 0)
        };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiary");
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);
        button.Content = content;
        button.Click += (_, _) =>
        {
            var menu = RoutingUi.BuildMenu(provider, _routing, value => StrategyChangeRequested?.Invoke(provider, value));
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        right.Children.Add(button);
        if (provider == "codex" && routing.CodexServiceMode is { } mode)
        {
            var fastMode = RoutingUi.BuildCodexFastModeSwitch(mode, _canManageRouting,
                enabled => CodexFastModeChangeRequested?.Invoke(enabled) ?? Task.CompletedTask);
            fastMode.Margin = new Thickness(14, 0, 0, 0);
            right.Children.Add(fastMode);
        }
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return new Border { Padding = new Thickness(12, 8, 12, 6), Child = grid };
    }

    private FrameworkElement BuildAccountRow(
        AccountSnapshot account,
        AppSettings settings,
        bool showPriority,
        string? upTargetId,
        string? downTargetId,
        int avatarIndex)
    {
        var row = new Border { Padding = new Thickness(12, 5, 12, 5), MinHeight = 42 };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // avatar
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // name box
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // caption
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // priority controls
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // status + toggle

        var initial = string.IsNullOrWhiteSpace(account.DisplayName) ? "?" : char.ToUpperInvariant(account.DisplayName.Trim()[0]).ToString();
        FrameworkElement avatar;
        var iconSource = ProviderIcons.ForProvider(account.Provider);
        if (iconSource != null)
        {
            avatar = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0), Opacity = account.IsActive ? 1 : 0.55,
                Child = new Image
                {
                    Source = iconSource, Stretch = Stretch.Uniform,
                    Margin = new Thickness(3)
                }
            };
        }
        else
        {
            string bgKey, fgKey;
            if (account.Provider == "opencode-go")
            {
                (bgKey, fgKey) = ("AvatarGreenBg", "AvatarGreenFg");
            }
            else
            {
                (bgKey, fgKey) = (avatarIndex % 3) switch
                {
                    0 => ("AvatarBlueBg", "AvatarBlueFg"),
                    1 => ("AvatarTealBg", "AvatarTealFg"),
                    _ => ("AvatarVioletBg", "AvatarVioletFg")
                };
            }
            avatar = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                Background = (Brush)FindResource(bgKey),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = initial, FontSize = UiFont.Size(10.5), FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource(fgKey),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
        }
        Grid.SetColumn(avatar, 0);
        grid.Children.Add(avatar);

        bool hasAlias = settings.AccountAliases.TryGetValue(account.Id, out var alias) && !string.IsNullOrWhiteSpace(alias);
        string CaptionText()
        {
            var bits = new List<string>();
            if (!account.IsActive) bits.Add(Loc.T("S_Settings_AccountStoppedCaption"));
            if (hasAlias) bits.Add(account.DisplayName);
            return string.Join(", ", bits);
        }
        var caption = new TextBlock
        {
            Text = CaptionText(),
            FontSize = UiFont.Size(11.5),
            Foreground = (Brush)FindResource("TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var nameBox = new TextBox
        {
            Style = (Style)FindResource("AppTextBoxStyle"),
            Height = 27, Width = 250,
            Padding = new Thickness(6, 0, 6, 0),
            FontSize = UiFont.Size(11.5),
            VerticalAlignment = VerticalAlignment.Center,
            Text = hasAlias ? alias!.Trim() : account.DisplayName,
            ToolTip = Loc.T("S_Settings_AliasTooltip")
        };
        void CommitAlias()
        {
            var text = (nameBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text) || string.Equals(text, account.DisplayName, StringComparison.Ordinal))
            {
                text = "";
                nameBox.Text = account.DisplayName;
            }
            bool changed = false;
            if (text == "")
            {
                if (settings.AccountAliases.Remove(account.Id)) changed = true;
                hasAlias = false;
            }
            else
            {
                if (!settings.AccountAliases.TryGetValue(account.Id, out var old) || old != text)
                {
                    settings.AccountAliases[account.Id] = text;
                    changed = true;
                }
                hasAlias = true;
            }
            caption.Text = CaptionText();
            if (changed) Changed?.Invoke(SettingsChange.Accounts);
        }
        nameBox.LostFocus += (_, _) => { if (!_buildingAccounts) CommitAlias(); };
        nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitAlias(); e.Handled = true; } };
        Grid.SetColumn(nameBox, 1);
        grid.Children.Add(nameBox);
        Grid.SetColumn(caption, 2);
        grid.Children.Add(caption);

        var priorityPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 10, 0),
            Visibility = showPriority ? Visibility.Visible : Visibility.Collapsed
        };
        string priorityTip = _canManageRouting
            ? Loc.T("S_Priority_Tooltip")
            : Loc.T("S_Priority_ReadOnlyTip");
        priorityPanel.Children.Add(new TextBlock
        {
            Text = account.Priority > 0 ? $"#{account.Priority}" : "—",
            FontSize = UiFont.Size(11),
            Foreground = (Brush)FindResource("TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0),
            ToolTip = priorityTip
        });
        var up = new Button
        {
            Style = (Style)FindResource("PriorityButtonStyle"),
            IsEnabled = _canManageRouting && upTargetId != null,
            ToolTip = _canManageRouting ? Loc.T("S_Priority_MoveUp") : priorityTip,
            Focusable = false,
            Content = new TextBlock { Text = "\uE70E", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = UiFont.Size(8) }
        };
        up.Click += (_, e) =>
        {
            e.Handled = true;
            if (upTargetId != null)
                PriorityMoveRequested?.Invoke(new AccountMoveRequest(account.Provider, account.Id, upTargetId, true));
        };
        priorityPanel.Children.Add(up);
        var down = new Button
        {
            Style = (Style)FindResource("PriorityButtonStyle"),
            IsEnabled = _canManageRouting && downTargetId != null,
            ToolTip = _canManageRouting ? Loc.T("S_Priority_MoveDown") : priorityTip,
            Focusable = false,
            Content = new TextBlock { Text = "\uE70D", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = UiFont.Size(8) }
        };
        down.Click += (_, e) =>
        {
            e.Handled = true;
            if (downTargetId != null)
                PriorityMoveRequested?.Invoke(new AccountMoveRequest(account.Provider, account.Id, downTargetId, false));
        };
        priorityPanel.Children.Add(down);
        Grid.SetColumn(priorityPanel, 3);
        grid.Children.Add(priorityPanel);

        bool visible = !settings.HiddenAccounts.Contains(account.Id);
        string activeTip = _canManageRouting
            ? Loc.T("S_Settings_ActiveTooltip")
            : Loc.T("S_Settings_ActiveReadOnlyTip");
        var activeStatus = new TextBlock
        {
            Text = account.IsActive ? Loc.T("S_Settings_AccountActive") : Loc.T("S_Settings_AccountOff"),
            FontSize = UiFont.Size(11.5),
            Foreground = (Brush)FindResource(account.IsActive ? "TextSecondary" : "TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            MinWidth = 56,
            TextAlignment = TextAlignment.Right,
            ToolTip = activeTip
        };
        var activeToggle = new ToggleButton
        {
            Style = (Style)FindResource("ToggleSwitchStyle"),
            IsChecked = account.IsActive,
            IsEnabled = _canManageRouting,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = activeTip
        };
        activeToggle.Click += (_, _) =>
        {
            if (_buildingAccounts) return;
            if (!_canManageRouting)
            {
                activeToggle.IsChecked = account.IsActive;
                return;
            }
            bool desired = activeToggle.IsChecked == true;
            if (desired == account.IsActive)
            {
                activeToggle.IsChecked = account.IsActive;
                return;
            }
            // Wait for OmniRoute confirmation; the row is rebuilt from state on success.
            activeToggle.IsChecked = account.IsActive;
            AccountActiveChangeRequested?.Invoke(account.Id, desired);
        };
        var activeGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        activeGroup.Children.Add(activeStatus);
        activeGroup.Children.Add(activeToggle);

        var status = new TextBlock
        {
            Text = visible ? Loc.T("S_Settings_AccountShown") : Loc.T("S_Settings_AccountHidden"),
            FontSize = UiFont.Size(11.5),
            Foreground = (Brush)FindResource(visible ? "TextSecondary" : "TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            MinWidth = 48,
            TextAlignment = TextAlignment.Right
        };
        var toggle = new ToggleButton
        {
            Style = (Style)FindResource("ToggleSwitchStyle"),
            IsChecked = visible,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("S_Settings_VisibilityTooltip")
        };
        toggle.Click += (_, _) =>
        {
            if (_buildingAccounts) return;
            bool vis = toggle.IsChecked == true;
            if (vis) settings.HiddenAccounts.Remove(account.Id);
            else if (!settings.HiddenAccounts.Contains(account.Id)) settings.HiddenAccounts.Add(account.Id);
            status.Text = vis ? Loc.T("S_Settings_AccountShown") : Loc.T("S_Settings_AccountHidden");
            status.Foreground = (Brush)FindResource(vis ? "TextSecondary" : "TextTertiary");
            Changed?.Invoke(SettingsChange.Accounts);
        };
        var visibilityGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        visibilityGroup.Children.Add(status);
        visibilityGroup.Children.Add(toggle);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(activeGroup);
        right.Children.Add(visibilityGroup);
        Grid.SetColumn(right, 4);
        grid.Children.Add(right);

        row.Child = grid;
        return row;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class FontChoice
    {
        public string Name { get; init; } = "";
        public string Value { get; init; } = "";
        public override string ToString() => Name;
    }

    private static IEnumerable<T> FindLogicalChildren<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var raw in LogicalTreeHelper.GetChildren(root))
        {
            if (raw is not DependencyObject child) continue;
            if (child is T t) yield return t;
            foreach (var sub in FindLogicalChildren<T>(child)) yield return sub;
        }
    }
}
