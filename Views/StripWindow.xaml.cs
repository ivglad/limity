using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Limity.Models;
using Limity.Services;

namespace Limity.Views;

public partial class StripWindow : UserControl
{
    private HwndSource? _host;
    private IntPtr _taskbar;
    private bool _hostCreateFailedLogged;
    public IntPtr Handle => _host is { IsDisposed: false } ? _host.Handle : IntPtr.Zero;
    public event Action? LeftClick;
    public event Action? RightClick;
    public event Action? HoverChanged;
    public event Action? LayoutChanged;

    private const double BaseLabelSize = 10.0;
    private const double BaseValueSize = 12.5;
    private const double BaseValueGap = 10.0;
    private const double BaseRowHeight = 17.0;
    private const double BaseRowGap = 1.0;
    private const double BaseVerticalPadding = 3.0;
    private const double BaseLabelGap = 6.0;
    private const double BaseIconGap = 8.0;
    private const double DividerColumnWidth = 14.0;
    private const double PillPaddingLeft = 8.0;
    private const double PillPaddingRight = 9.0;
    private const double IconSize = 16.0;
    private const double MinStripHeight = 30.0;
    private const double MaxStripHeight = 46.0;
    private const int MaxColumns = 10;

    private static readonly SolidColorBrush IdleBrush = CreateIdleBrush();
    private bool _active;
    private bool _isDark = true;
    private Brush _dotBrush = Brushes.Gray;
    private AppState? _state;
    private AppSettings? _settings;

    private static SolidColorBrush CreateIdleBrush()
    {
        // Alpha 1 (not 0): layered windows pass clicks through fully transparent pixels.
        var b = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        b.Freeze();
        return b;
    }

    public StripWindow()
    {
        InitializeComponent();
        ApplyTheme(true);
    }

    public void ApplyTheme(bool dark)
    {
        _isDark = dark;
        Color c(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        var icon = new SolidColorBrush(dark ? Colors.White : c("#FF1A1A1A"));
        var label = new SolidColorBrush(dark ? c("#99FFFFFF") : c("#99000000"));
        var divider = new SolidColorBrush(dark ? c("#21FFFFFF") : c("#26000000"));
        var hover = new SolidColorBrush(dark ? c("#17FFFFFF") : c("#0F000000"));
        var dotBorder = new SolidColorBrush(dark ? c("#FF232528") : c("#FFF3F3F3"));

        Resources["StripIconBrush"] = icon;
        Resources["StripLabelBrush"] = label;
        Resources["StripDivider"] = divider;
        Resources["StripHover"] = hover;
        Resources["StripMuted"] = new SolidColorBrush(dark ? c("#80FFFFFF") : c("#73000000"));
        Resources["StripDotBorder"] = dotBorder;
        if (_state != null && _settings != null) UpdateState(_state, _settings);
        else { _dotBrush = QuotaColors.Brush(_settings ?? new AppSettings(), "gray", dark); ApplyDot(); }
    }

    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        UpdatePillBackground();
    }

    private static double MeasureText(string text, double fontSize, FontWeight weight)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = UiFont.StripFamily,
            FontSize = fontSize,
            FontWeight = weight,
            FontStretch = FontStretches.Normal,
            FontStyle = FontStyles.Normal
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(tb.DesiredSize.Width) + 1;
    }

    private static void EnsureColumns(StackPanel panel, double[] widths, double gap, double fontSize)
    {
        int columns = widths.Length;
        while (panel.Children.Count < columns)
        {
            panel.Children.Add(new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        while (panel.Children.Count > columns)
            panel.Children.RemoveAt(panel.Children.Count - 1);
        for (int i = 0; i < columns; i++)
        {
            var cell = (TextBlock)panel.Children[i];
            cell.Width = widths[i];
            cell.FontSize = fontSize;
            cell.Margin = new Thickness(i == 0 ? 0 : gap, 0, 0, 0);
        }
    }

    private sealed record Cell(AccountSnapshot Account, QuotaSnapshot Quota, double? Pct);

    private static List<Cell> BuildCells(ProviderGroupData group, DateTimeOffset now)
    {
        var cells = new List<Cell>();
        foreach (var account in group.Accounts)
        {
            var quotas = account.Quotas
                .OrderBy(q => q.Key switch { "session" => 0, "weekly" => 1, "mcp_monthly" => 2, _ => 9 })
                .ThenBy(q => q.Key);
            foreach (var quota in quotas)
            {
                double? pct = (quota.ResetAt.HasValue && quota.ResetAt.Value <= now) ? null : quota.RemainingPercentage;
                cells.Add(new Cell(account, quota, pct));
            }
        }
        return cells;
    }

    public void UpdateState(AppState state, AppSettings settings)
    {
        _state = state;
        _settings = settings;
        var now = DateTimeOffset.UtcNow;
        bool failed = state.Status is ConnectionStatusKind.Offline or ConnectionStatusKind.AuthError or ConnectionStatusKind.NotConfigured;
        bool loading = state.Status == ConnectionStatusKind.Loading;
        bool dimAll = failed || loading;

        var groups = ProviderCatalog.Groups(state, settings, onlyWithQuotaAccounts: true);
        var stripGroups = groups.Take(2).ToList();
        while (stripGroups.Count < 2) stripGroups.Add(null!);
        int hiddenProviders = Math.Max(0, groups.Count - 2);
        bool providerOverflow = hiddenProviders > 0;

        var cells1 = stripGroups[0] != null ? BuildCells(stripGroups[0], now) : new List<Cell>();
        var cells2 = stripGroups[1] != null ? BuildCells(stripGroups[1], now) : new List<Cell>();
        bool overflow1 = cells1.Count > MaxColumns;
        int row2Capacity = MaxColumns - (providerOverflow ? 1 : 0);
        bool overflow2 = cells2.Count > row2Capacity;
        var show1 = overflow1 ? cells1.Take(MaxColumns - 1).ToList() : cells1;
        var show2 = overflow2 ? cells2.Take(row2Capacity - 1).ToList() : cells2;
        int hidden1 = cells1.Count - show1.Count;
        int hidden2 = cells2.Count - show2.Count;
        string providerHint = providerOverflow
            ? Loc.F("S_Strip_MoreProvidersFormat",
                QuotaFormat.ProvidersCount(hiddenProviders),
                string.Join(", ", groups.Skip(2).Select(g => g.ShortTitle)))
            : "";

        Row1Grid.Visibility = stripGroups[0] != null ? Visibility.Visible : Visibility.Collapsed;
        Row2Grid.Visibility = stripGroups[1] != null ? Visibility.Visible : Visibility.Collapsed;
        Row1Label.Text = stripGroups[0]?.ShortTitle ?? "";
        Row2Label.Text = stripGroups[1]?.ShortTitle ?? "";
        Row2Label.ToolTip = providerOverflow ? providerHint : null;

        int displayColumns1 = show1.Count + (overflow1 ? 1 : 0);
        int displayColumns2 = show2.Count + (overflow2 ? 1 : 0) + (providerOverflow ? 1 : 0);
        int columns = Math.Max(3, Math.Max(displayColumns1, displayColumns2));

        // Typography matches the neighboring taskbar widget (Loady): 9.5 pt labels, 12.5 pt values,
        // with the same 110% strip baseline so the default 100% setting looks right.
        double scale = UiFont.StripScale;
        double labelSize = BaseLabelSize * scale;
        double valueSize = BaseValueSize * scale;
        double rowHeight = BaseRowHeight * scale;
        double rowGap = Math.Max(1.0, BaseRowGap * scale);
        double verticalPadding = BaseVerticalPadding * scale;
        double labelGap = BaseLabelGap * scale;
        double iconGap = BaseIconGap * scale;

        double idealHeight = 2 * rowHeight + rowGap + 2 * verticalPadding;
        double targetHeight = Math.Clamp(Math.Round(idealHeight, 2), MinStripHeight, MaxStripHeight);

        double labelWidth = 0;
        if (!string.IsNullOrEmpty(Row1Label.Text))
            labelWidth = Math.Max(labelWidth, MeasureText(Row1Label.Text, labelSize, FontWeights.Medium));
        if (!string.IsNullOrEmpty(Row2Label.Text))
            labelWidth = Math.Max(labelWidth, MeasureText(Row2Label.Text, labelSize, FontWeights.Medium));
        labelWidth = Math.Ceiling(labelWidth) + labelGap;

        double valueGap = BaseValueGap * scale;
        string CellText(Cell cell) => cell.Pct.HasValue
            ? $"{Math.Round(cell.Pct.Value):0}%"
            : (loading ? "…" : "—");
        string? Row1Text(int i)
        {
            if (overflow1 && i == show1.Count) return $"+{hidden1}";
            return i < show1.Count ? CellText(show1[i]) : null;
        }
        string? Row2Text(int i)
        {
            if (providerOverflow && i == displayColumns2 - 1) return $"+{hiddenProviders}";
            if (overflow2 && i == show2.Count) return $"+{hidden2}";
            return i < show2.Count ? CellText(show2[i]) : null;
        }
        var columnWidths = new double[columns];
        double fallbackWidth = Math.Max(MeasureText("100%", valueSize, FontWeights.SemiBold),
            MeasureText("+99", valueSize, FontWeights.SemiBold));
        for (int i = 0; i < columns; i++)
        {
            double width = 0;
            var t1 = Row1Text(i);
            var t2 = Row2Text(i);
            if (t1 != null) width = Math.Max(width, MeasureText(t1, valueSize, FontWeights.SemiBold));
            if (t2 != null) width = Math.Max(width, MeasureText(t2, valueSize, FontWeights.SemiBold));
            columnWidths[i] = width > 0 ? width : fallbackWidth;
        }
        double targetWidth = Math.Ceiling(
            DividerColumnWidth + PillPaddingLeft + PillPaddingRight + IconSize + iconGap +
            labelWidth + columnWidths.Sum() + Math.Max(0, columns - 1) * valueGap);

        Row1Grid.Height = rowHeight;
        Row2Grid.Height = rowHeight;
        Row2Grid.Margin = new Thickness(0, rowGap, 0, 0);
        Row1Label.FontSize = labelSize;
        Row2Label.FontSize = labelSize;
        Row1LabelColumn.Width = new GridLength(labelWidth, GridUnitType.Pixel);
        Row2LabelColumn.Width = new GridLength(labelWidth, GridUnitType.Pixel);
        RowsPanel.Margin = new Thickness(iconGap, 0, 0, 0);
        RootGrid.Width = targetWidth;
        RootGrid.Height = targetHeight;
        StripPill.Height = targetHeight;
        EnsureColumns(Row1Values, columnWidths, valueGap, valueSize);
        EnsureColumns(Row2Values, columnWidths, valueGap, valueSize);

        bool layoutChanged = Math.Abs(Width - targetWidth) > 0.1 || Math.Abs(Height - targetHeight) > 0.1;
        if (layoutChanged)
        {
            Width = targetWidth;
            Height = targetHeight;
            LayoutChanged?.Invoke();
        }

        var fullBrush = QuotaColors.Brush(settings, "full", _isDark);
        var mediumBrush = QuotaColors.Brush(settings, "medium", _isDark);
        var lowBrush = QuotaColors.Brush(settings, "low", _isDark);
        var stoppedBrush = QuotaColors.Brush(settings, "stopped", _isDark);
        var mutedBrush = QuotaColors.Brush(settings, "muted", _isDark);
        var grayBrush = QuotaColors.Brush(settings, "gray", _isDark);

        double? minValid = null;
        foreach (var g in groups)
            foreach (var a in g.Accounts)
            {
                if (!a.IsActive) continue;
                foreach (var q in a.Quotas)
                {
                    if (q.ResetAt.HasValue && q.ResetAt.Value <= now) continue;
                    minValid = !minValid.HasValue ? q.RemainingPercentage : Math.Min(minValid.Value, q.RemainingPercentage);
                }
            }
        void SetCell(TextBlock tb, Cell? cell, bool overflow, int hidden, bool hasSlot)
        {
            tb.ToolTip = null;
            if (!hasSlot)
            {
                tb.Text = "";
                tb.Foreground = mutedBrush;
                return;
            }
            if (overflow)
            {
                tb.Text = $"+{hidden}";
                tb.Foreground = mutedBrush;
                return;
            }
            if (cell == null)
            {
                tb.Text = "";
                tb.Foreground = mutedBrush;
                return;
            }
            if (cell.Pct == null)
            {
                tb.Text = loading ? "…" : "—";
                tb.Foreground = !cell.Account.IsActive ? stoppedBrush : mutedBrush;
                return;
            }
            tb.Text = $"{Math.Round(cell.Pct.Value):0}%";
            if (dimAll)
            {
                tb.Foreground = mutedBrush;
                return;
            }
            if (!cell.Account.IsActive)
            {
                tb.Foreground = stoppedBrush;
                return;
            }
            var sev = QuotaFormat.Severity(cell.Pct.Value, settings.LowQuotaThreshold, settings.FullThresholdPercent);
            tb.Foreground = sev == "low" ? lowBrush : sev == "medium" ? mediumBrush : fullBrush;
            minValid = !minValid.HasValue ? cell.Pct.Value : Math.Min(minValid.Value, cell.Pct.Value);
        }

        for (int i = 0; i < columns; i++)
        {
            bool has1 = i < displayColumns1;
            Cell? c1 = !overflow1 || i < show1.Count ? (i < show1.Count ? show1[i] : null) : null;
            SetCell((TextBlock)Row1Values.Children[i], c1, overflow1 && i == show1.Count, hidden1, has1);

            bool has2 = i < displayColumns2;
            bool providerCell = providerOverflow && i == displayColumns2 - 1;
            if (providerCell)
            {
                var tb = (TextBlock)Row2Values.Children[i];
                tb.Text = $"+{hiddenProviders}";
                tb.Foreground = mutedBrush;
                tb.ToolTip = providerHint;
                continue;
            }
            Cell? c2 = !overflow2 || i < show2.Count ? (i < show2.Count ? show2[i] : null) : null;
            SetCell((TextBlock)Row2Values.Children[i], c2, overflow2 && i == show2.Count, hidden2, has2);
        }

        if (failed || loading)
        {
            _dotBrush = grayBrush;
        }
        else if (minValid.HasValue)
        {
            var sev = QuotaFormat.Severity(minValid.Value, settings.LowQuotaThreshold, settings.FullThresholdPercent);
            _dotBrush = sev == "low" ? lowBrush : sev == "medium" ? mediumBrush : fullBrush;
        }
        else if (state.Accounts.Any(a => settings.IsVisible(a) && !a.IsActive))
        {
            _dotBrush = stoppedBrush;
        }
        else
        {
            _dotBrush = grayBrush;
        }
        ApplyDot();

        StripPill.ToolTip = BuildTooltip(state, settings, groups, failed, loading);
    }

    // ---------- Rich hover card ----------

    private static Color HexColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static SolidColorBrush BrushOf(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private Color SeverityColor(AppSettings settings, string severity) =>
        QuotaColors.Resolve(settings, severity, _isDark);

    private static string ResolveSeverity(double? pct, bool stopped, bool dimAll, int low, int full)
    {
        if (pct == null) return stopped ? "stopped" : "muted";
        if (dimAll) return "muted";
        if (stopped) return "stopped";
        return QuotaFormat.Severity(pct.Value, low, full);
    }

    private ToolTip BuildTooltip(
        AppState state,
        AppSettings settings,
        List<ProviderGroupData> groups,
        bool failed,
        bool loading)
    {
        bool dark = _isDark;
        bool dimAll = failed || loading;
        Color cardBg = dark ? HexColor("#FF2B2B2B") : HexColor("#FFF2F2F2");
        Color border = dark ? HexColor("#17FFFFFF") : HexColor("#18000000");
        Color divider = dark ? HexColor("#13FFFFFF") : HexColor("#12000000");
        Color titleColor = dark ? Colors.White : HexColor("#FF1A1A1A");
        Color updatedColor = dark ? HexColor("#FF8D8D8D") : HexColor("#FF6E6E6E");
        Color groupColor = dark ? HexColor("#FFF1F1F1") : HexColor("#FF1A1A1A");
        Color countColor = dark ? HexColor("#FF8B8B8B") : HexColor("#FF6E6E6E");
        Color nameColor = dark ? HexColor("#FFDEDEDE") : HexColor("#FF1F1F1F");
        Color stoppedNameColor = dark ? HexColor("#FFA3A3A3") : HexColor("#FF767676");
        Color tagBg = dark ? HexColor("#14FFFFFF") : HexColor("#0F000000");
        Color tagBorder = dark ? HexColor("#16FFFFFF") : HexColor("#12000000");
        Color tagText = dark ? HexColor("#FFA7A7A7") : HexColor("#FF666666");
        Color ocLabelColor = dark ? HexColor("#FFCFCFCF") : HexColor("#FF333333");
        Color ocNameColor = dark ? HexColor("#FFE9E9E9") : HexColor("#FF1A1A1A");
        Color footerColor = dark ? HexColor("#FF8F8F8F") : HexColor("#FF6E6E6E");
        Color avatarBg = dark ? HexColor("#FF26492F") : HexColor("#FFD5EFD8");
        Color avatarFg = dark ? HexColor("#FFB7ECC2") : HexColor("#FF23602E");
        int low = settings.LowQuotaThreshold;
        int full = settings.FullThresholdPercent;

        var root = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var markStyle = Application.Current?.TryFindResource("AppMarkStyle") as Style;
        var mark = new ContentControl { Width = UiFont.Size(20), Height = UiFont.Size(20), VerticalAlignment = VerticalAlignment.Center, Focusable = false };
        if (markStyle != null) mark.Style = markStyle;
        header.Children.Add(mark);
        var titleText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(settings.AppName) ? "Limity" : settings.AppName.Trim(),
            FontSize = UiFont.Size(13), FontWeight = FontWeights.SemiBold, Foreground = BrushOf(titleColor),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(titleText, 1);
        header.Children.Add(titleText);
        var updated = new TextBlock
        {
            Text = state.LastSuccessAt.HasValue
                ? Loc.F("S_Strip_UpdatedFormat", state.LastSuccessAt.Value)
                : Loc.T("S_Flyout_NoData"),
            FontSize = UiFont.Size(11), Foreground = BrushOf(updatedColor), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(updated, 2);
        header.Children.Add(updated);
        root.Children.Add(header);
        root.Children.Add(new Border { Height = 1, Background = BrushOf(divider), Margin = new Thickness(0, UiFont.Size(9), 0, UiFont.Size(8)) });

        FrameworkElement GroupHeader(string title, string count)
        {
            var g = new Grid { Margin = new Thickness(2, 0, 2, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = title, FontSize = UiFont.Size(11.5), FontWeight = FontWeights.SemiBold, Foreground = BrushOf(groupColor) });
            var cnt = new TextBlock { Text = count, FontSize = UiFont.Size(10.5), Foreground = BrushOf(countColor) };
            Grid.SetColumn(cnt, 1);
            g.Children.Add(cnt);
            return g;
        }

        FrameworkElement Badge(string text, string severity)
        {
            var color = SeverityColor(settings, severity);
            double alpha = severity switch { "full" => 0.12, "medium" => 0.14, "low" => 0.15, "stopped" => 0.14, _ => 0.09 };
            var bg = Color.FromArgb((byte)Math.Round(alpha * 255), color.R, color.G, color.B);
            return new Border
            {
                Width = UiFont.Size(56), Height = UiFont.Size(21), CornerRadius = new CornerRadius(5), Margin = new Thickness(UiFont.Size(8), 0, 0, 0),
                Background = BrushOf(bg), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text, FontSize = UiFont.Size(12), FontWeight = FontWeights.SemiBold,
                    Foreground = BrushOf(color), HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        FrameworkElement Tag(string text)
        {
            return new Border
            {
                Margin = new Thickness(UiFont.Size(6), 0, 0, 0),
                Padding = new Thickness(UiFont.Size(6), UiFont.Size(1), UiFont.Size(6), UiFont.Size(1)),
                CornerRadius = new CornerRadius(4),
                Background = BrushOf(tagBg), BorderBrush = BrushOf(tagBorder), BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = UiFont.Size(10), Foreground = BrushOf(tagText) }
            };
        }

        FrameworkElement ProviderMarker(string provider, string severity, double size)
        {
            var color = SeverityColor(settings, severity);
            var icon = ProviderIcons.ForProvider(provider);
            double marker = UiFont.Size(size);
            if (icon != null)
            {
                return new Border
                {
                    Width = marker + 4, Height = marker + 4, CornerRadius = new CornerRadius((marker + 4) / 2),
                    Background = Brushes.White, BorderBrush = BrushOf(color), BorderThickness = new Thickness(1.5),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, UiFont.Size(7), 0),
                    Child = new Image { Source = icon, Stretch = Stretch.Uniform, Margin = new Thickness(2) }
                };
            }
            return new Ellipse
            {
                Width = marker, Height = marker, Fill = BrushOf(color), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, UiFont.Size(7), 0)
            };
        }

        FrameworkElement GenericRow(
            string provider, string name, double? pct, bool stopped, bool stopTag,
            bool indented, bool useLabel, string label)
        {
            string pctText = pct.HasValue ? $"{Math.Round(pct.Value):0}%" : (loading ? "…" : "—");
            string sev = ResolveSeverity(pct, stopped, dimAll, low, full);
            var row = new Grid
            {
                Height = UiFont.Size(indented ? 24 : 26),
                Margin = indented ? new Thickness(UiFont.Size(20), 0, 2, 0) : new Thickness(2, 0, 2, 0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(ProviderMarker(provider, sev, indented ? 5 : 6));
            var nameGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var nameText = new TextBlock
            {
                Text = useLabel ? label : name,
                FontSize = UiFont.Size(indented ? 12 : 12.5),
                FontWeight = indented ? FontWeights.Normal : FontWeights.Medium,
                Foreground = BrushOf(stopped ? stoppedNameColor : (indented ? ocLabelColor : nameColor)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            nameGrid.Children.Add(nameText);
            if (stopTag && !indented)
            {
                var tag = Tag(Loc.T("S_Tag_Stopped"));
                Grid.SetColumn(tag, 1);
                nameGrid.Children.Add(tag);
            }
            Grid.SetColumn(nameGrid, 1);
            row.Children.Add(nameGrid);
            var badge = Badge(pctText, sev);
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
            return row;
        }

        int totalAccounts = groups.Sum(g => g.Accounts.Count);
        var shownGroups = groups.Take(6).ToList();
        int hiddenProviders = groups.Count - shownGroups.Count;
        const int maxRows = 14;
        int contentLeft = Math.Max(0, maxRows - shownGroups.Count);
        int groupsLeft = shownGroups.Count;
        int renderedAccounts = 0;
        bool truncated = hiddenProviders > 0;

        double? MinPct(AccountSnapshot account)
        {
            double? min = null;
            foreach (var q in account.Quotas)
            {
                if (q.ResetAt.HasValue && q.ResetAt.Value <= DateTimeOffset.UtcNow) continue;
                min = !min.HasValue ? q.RemainingPercentage : Math.Min(min.Value, q.RemainingPercentage);
            }
            return min;
        }

        foreach (var group in shownGroups)
        {
            if (contentLeft <= 0 && renderedAccounts > 0) { truncated = true; break; }
            root.Children.Add(GroupHeader(group.Title, QuotaFormat.AccountsCount(group.Accounts.Count)));
            int budget = Math.Max(1, contentLeft / Math.Max(1, groupsLeft));
            groupsLeft--;
            int groupRendered = 0;

            foreach (var account in group.Accounts)
            {
                if (account.Quotas.Count == 0) continue;
                if (budget <= 0) { truncated = true; break; }
                bool stopped = !account.IsActive;
                string name = settings.DisplayNameFor(account);
                if (account.Quotas.Count == 1 || budget == 1)
                {
                    double? pct = MinPct(account);
                    root.Children.Add(GenericRow(account.Provider, name, pct, stopped, stopped, false, false, name));
                    budget--; contentLeft--;
                }
                else
                {
                    var nameRow = new Grid { Height = UiFont.Size(22), Margin = new Thickness(2, 2, 2, 2) };
                    nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    double avatarSize = UiFont.Size(18);
                    var avatar = new Border
                    {
                        Width = avatarSize, Height = avatarSize, CornerRadius = new CornerRadius(avatarSize / 2),
                        Background = BrushOf(avatarBg), VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(name) ? "?" : char.ToUpperInvariant(name.Trim()[0]).ToString(),
                            FontSize = UiFont.Size(9), FontWeight = FontWeights.SemiBold, Foreground = BrushOf(avatarFg),
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    nameRow.Children.Add(avatar);
                    var accountName = new TextBlock
                    {
                        Text = name, FontSize = UiFont.Size(12), FontWeight = FontWeights.SemiBold,
                        Foreground = BrushOf(stopped ? stoppedNameColor : ocNameColor),
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(UiFont.Size(7), 0, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(accountName, 1);
                    nameRow.Children.Add(accountName);
                    if (stopped)
                    {
                        var tag = Tag(Loc.T("S_Tag_Stopped"));
                        Grid.SetColumn(tag, 2);
                        nameRow.Children.Add(tag);
                    }
                    root.Children.Add(nameRow);
                    budget--; contentLeft--;

                    var ordered = account.Quotas
                        .OrderBy(x => x.Key switch { "session" => 0, "weekly" => 1, "mcp_monthly" => 2, _ => 9 })
                        .ThenBy(x => x.Key)
                        .ToList();
                    int windowBudget = Math.Min(ordered.Count, Math.Max(0, budget));
                    foreach (var q in ordered.Take(windowBudget))
                    {
                        double? pct = (q.ResetAt.HasValue && q.ResetAt.Value <= DateTimeOffset.UtcNow) ? null : q.RemainingPercentage;
                        root.Children.Add(GenericRow(account.Provider, name, pct, stopped, false, true, true, QuotaFormat.LocalizeQuotaLabel(q, account.Provider)));
                        budget--; contentLeft--;
                    }
                    if (windowBudget < ordered.Count) truncated = true;
                }
                renderedAccounts++;
                groupRendered++;
            }
            if (groupRendered < group.Accounts.Count(a => a.Quotas.Count > 0)) truncated = true;
            if (groupRendered > 0 && group != shownGroups[^1])
                root.Children.Add(new Border { Height = 1, Background = BrushOf(divider), Margin = new Thickness(2, UiFont.Size(8), 2, UiFont.Size(8)) });
        }

        if (renderedAccounts == 0 && !failed && !loading)
            root.Children.Add(new TextBlock { Text = Loc.T("S_Tooltip_NoVisibleAccounts"), FontSize = UiFont.Size(12), Foreground = BrushOf(updatedColor), Margin = new Thickness(2, 2, 2, 4) });
        if (truncated && (totalAccounts > renderedAccounts || hiddenProviders > 0))
        {
            var parts = new List<string>();
            if (totalAccounts > renderedAccounts) parts.Add(QuotaFormat.AccountsCount(totalAccounts - renderedAccounts));
            if (hiddenProviders > 0) parts.Add(QuotaFormat.ProvidersCount(hiddenProviders));
            root.Children.Add(new TextBlock
            {
                Text = Loc.F("S_Tooltip_MoreFormat", string.Join(Loc.T("S_Tooltip_ListAnd"), parts)),
                FontSize = UiFont.Size(11), Foreground = BrushOf(updatedColor), Margin = new Thickness(2, 4, 2, 2)
            });
        }

        root.Children.Add(new Border
        {
            BorderBrush = BrushOf(divider), BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(0, 7, 0, 0),
            Child = new TextBlock { Text = Loc.T("S_Tooltip_ClickToOpen"), FontSize = UiFont.Size(11), Foreground = BrushOf(footerColor) }
        });

        var card = new Border
        {
            Width = UiFont.Size(352), Background = BrushOf(cardBg), BorderBrush = BrushOf(border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(UiFont.Size(14), UiFont.Size(12), UiFont.Size(14), UiFont.Size(9)), Margin = new Thickness(12),
            Child = root,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.45, Color = Colors.Black }
        };
        return new ToolTip
        {
            Style = (Style)FindResource("StripTooltipStyle"), Content = card,
            FontFamily = UiFont.Family,
            PlacementTarget = StripPill, Placement = PlacementMode.Custom, CustomPopupPlacementCallback = PlaceTooltip
        };
    }

    private CustomPopupPlacement[] PlaceTooltip(Size popupSize, Size targetSize, Point offset)
    {
        const double gap = 8;
        const double shadow = 12;
        var dpi = VisualTreeHelper.GetDpi(StripPill);
        double sx = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        double sy = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;
        var target = StripPill.PointToScreen(new Point(0, 0));
        double targetLeft = target.X / sx;
        double targetTop = target.Y / sy;
        var work = SystemParameters.WorkArea;
        double cardW = Math.Max(0, popupSize.Width - shadow * 2);
        double cardH = Math.Max(0, popupSize.Height - shadow * 2);
        double x;
        if (targetLeft + cardW <= work.Right - gap)
            x = -shadow;
        else if (targetLeft + targetSize.Width - cardW >= work.Left + gap)
            x = targetSize.Width - cardW - shadow;
        else
        {
            double desiredLeft = Math.Clamp(targetLeft + targetSize.Width / 2 - cardW / 2, work.Left + gap, work.Right - cardW - gap);
            x = desiredLeft - targetLeft - shadow;
        }
        double y = -popupSize.Height + shadow - gap;
        if (targetTop + y < work.Top + gap)
            y = targetSize.Height + gap - shadow;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private void ApplyDot()
    {
        if (!IsInitialized) return;
        StatusDot.Fill = _dotBrush;
    }

    private void UpdatePillBackground()
    {
        if (_active || IsMouseOver)
            StripPill.SetResourceReference(Border.BackgroundProperty, "StripHover");
        else
            StripPill.Background = IdleBrush;
    }

    public void PositionAt(IntPtr taskbar, int x, int y, int width, int height)
    {
        // Start moves Explorer above the desktop's topmost windows. A child HWND
        // follows the taskbar into that layer, including during the transition.
        var point = new Native.POINT { X = x, Y = y };
        if (!Native.ScreenToClient(taskbar, ref point)) return;
        if (_taskbar != taskbar || Handle == IntPtr.Zero)
        {
            Hide();
            HwndSource? host = null;
            try
            {
                var parameters = new HwndSourceParameters(Loc.T("S_Strip_AutomationName"), width, height)
                {
                    ParentWindow = taskbar,
                    WindowStyle = Native.WS_CHILD,
                    ExtendedWindowStyle = Native.WS_EX_NOACTIVATE,
                    UsesPerPixelTransparency = true,
                    PositionX = point.X,
                    PositionY = point.Y
                };
                host = new HwndSource(parameters);
                host.AddHook(OnTaskbarMessage);
                host.RootVisual = this;
                _host = host;
                _taskbar = taskbar;
                _hostCreateFailedLogged = false;
            }
            catch (Exception ex)
            {
                // At sign-in the taskbar may still be starting or briefly owned by
                // another desktop. Keep the app alive; the strip timer retries every second.
                try { host?.Dispose(); } catch { }
                _host = null;
                _taskbar = IntPtr.Zero;
                if (!_hostCreateFailedLogged)
                {
                    _hostCreateFailedLogged = true;
                    Log.Error("Strip host creation failed; will retry", ex);
                }
                return;
            }
        }
        else if (Native.GetWindowRect(Handle, out var r) && r.Left == x && r.Top == y &&
                 r.Width == width && r.Height == height && Native.IsWindowVisible(Handle))
        {
            return;
        }
        Native.SetWindowPos(Handle, IntPtr.Zero, point.X, point.Y, width, height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void Hide()
    {
        var host = _host;
        _host = null;
        _taskbar = IntPtr.Zero;
        host?.Dispose();
    }

    public Rect GetAnchorRectPx()
    {
        try
        {
            var p1 = StripPill.PointToScreen(new Point(0, 0));
            var p2 = StripPill.PointToScreen(new Point(StripPill.ActualWidth, StripPill.ActualHeight));
            return new Rect(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Abs(p2.X - p1.X), Math.Abs(p2.Y - p1.Y));
        }
        catch
        {
            return Rect.Empty;
        }
    }

    private void Strip_MouseEnter(object sender, MouseEventArgs e)
    {
        UpdatePillBackground();
        HoverChanged?.Invoke();
    }

    private void Strip_MouseLeave(object sender, MouseEventArgs e)
    {
        UpdatePillBackground();
        HoverChanged?.Invoke();
    }

    private IntPtr OnTaskbarMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        const int WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205;
        // Keep Explorer from taking focus before the flyout handles the click.
        if (message == WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)MA_NOACTIVATE;
        }

        if (message is WM_LBUTTONUP or WM_RBUTTONUP && _host?.CompositionTarget is { } target)
        {
            var point = new Point((short)lParam.ToInt64(), (short)(lParam.ToInt64() >> 16));
            var local = target.TransformFromDevice.Transform(point);
            if (StripPill.InputHitTest(TranslatePoint(local, StripPill)) != null)
            {
                handled = true;
                if (message == WM_LBUTTONUP) LeftClick?.Invoke();
                else RightClick?.Invoke();
            }
        }
        return IntPtr.Zero;
    }
}
