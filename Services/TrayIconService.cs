using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Limity.Models;

namespace Limity.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _icon;
    private Icon? _currentIcon;
    private string _iconKey = "";
    private bool _dark = true;
    private bool _visible;

    public event Action? LeftClick;
    public event Action? RightClick;

    public TrayIconService()
    {
        _icon = new NotifyIcon
        {
            Visible = false,
            Text = "Limity",
        };
        UpdateIcon(true, "full", new AppSettings());
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) LeftClick?.Invoke();
            else if (e.Button == MouseButtons.Right) RightClick?.Invoke();
        };
    }

    public void Update(AppState state, AppSettings settings, bool dark)
    {
        _dark = dark;
        if (_visible != settings.ShowTrayIcon)
        {
            _visible = settings.ShowTrayIcon;
            _icon.Visible = _visible;
        }
        if (!_visible) return;
        string status = "gray";
        if (state.Status is ConnectionStatusKind.Offline or ConnectionStatusKind.AuthError or ConnectionStatusKind.NotConfigured)
            status = "gray";
        else if (state.Status == ConnectionStatusKind.Ok)
        {
            var min = MinPercent(state, settings);
            if (min.HasValue)
            {
                var sev = QuotaFormat.Severity(min.Value, settings.LowQuotaThreshold, settings.FullThresholdPercent);
                status = sev; // full | medium | low
            }
            else if (state.Accounts.Any(a => settings.IsVisible(a) && !a.IsActive))
            {
                status = "stopped";
            }
        }
        UpdateIcon(dark, status, settings);
        _icon.Text = BuildTooltip(state, settings);
    }

    private static double? MinPercent(AppState state, AppSettings settings)
    {
        var now = DateTimeOffset.UtcNow;
        double? min = null;
        foreach (var a in state.Accounts)
        {
            if (!settings.IsVisible(a) || !a.IsActive) continue;
            foreach (var q in a.Quotas)
            {
                if (q.ResetAt.HasValue && q.ResetAt.Value <= now) continue;
                min = !min.HasValue ? q.RemainingPercentage : Math.Min(min.Value, q.RemainingPercentage);
            }
        }
        return min;
    }

    private static string BuildTooltip(AppState state, AppSettings settings)
    {
        var appName = string.IsNullOrWhiteSpace(settings.AppName) ? "Limity" : settings.AppName.Trim();
        if (state.Status is ConnectionStatusKind.Offline or ConnectionStatusKind.AuthError or ConnectionStatusKind.NotConfigured)
        {
            var time = state.LastSuccessAt.HasValue
                ? Loc.F("S_Tray_LastUpdateSuffix", state.LastSuccessAt.Value)
                : "";
            var prefix = state.Status switch
            {
                ConnectionStatusKind.Offline => Loc.T("S_Tray_Offline"),
                ConnectionStatusKind.AuthError => Loc.T("S_Tray_AccessDenied"),
                _ => Loc.T("S_Tray_NotConnected")
            };
            return Truncate($"{appName}: {prefix}{time}");
        }

        var groups = ProviderCatalog.Groups(state, settings, onlyWithQuotaAccounts: true);
        if (groups.Count == 0) return Truncate(Loc.F("S_Tray_NoVisibleAccounts", appName));

        var now = DateTimeOffset.UtcNow;
        var parts = new List<string>();
        foreach (var group in groups)
        {
            var pcts = group.Accounts
                .Where(a => a.IsActive)
                .SelectMany(a => a.Quotas)
                .Where(q => !q.ResetAt.HasValue || q.ResetAt.Value > now)
                .Select(q => q.RemainingPercentage)
                .ToList();
            if (pcts.Count > 0)
                parts.Add($"{group.ShortTitle} {Math.Round(pcts.Min()):0}%");
            else if (group.Accounts.Any(a => !a.IsActive))
                parts.Add(Loc.F("S_Tray_ProviderStopped", group.ShortTitle));
        }
        if (parts.Count == 0) return Truncate(Loc.F("S_Tray_NoVisibleAccounts", appName));

        // Keep the native tray tooltip within its 63-character limit and show
        // how many providers did not fit instead of cutting a provider name.
        const int maxParts = 3;
        int shown = Math.Min(parts.Count, maxParts);
        while (true)
        {
            var suffix = parts.Count > shown ? $", +{parts.Count - shown}" : "";
            var text = $"{appName}: {string.Join(", ", parts.Take(shown))}{suffix}";
            if (text.Length <= 63 || shown <= 1) return Truncate(text);
            shown--;
        }
    }

    private static string Truncate(string s) => s.Length <= 63 ? s : s[..60] + "…";

    private void UpdateIcon(bool dark, string status, AppSettings settings)
    {
        var wpfColor = QuotaColors.Resolve(settings, status, dark);
        var dotColor = Color.FromArgb(wpfColor.A, wpfColor.R, wpfColor.G, wpfColor.B);
        var key = $"{dark}|{status}|{QuotaColors.ToHex(wpfColor)}";
        if (key == _iconKey && _currentIcon != null) return;
        _iconKey = key;
        try
        {
            var newIcon = CreateIcon(dark, dotColor);
            var old = _currentIcon;
            _currentIcon = newIcon;
            _icon.Icon = newIcon;
            if (old != null)
            {
                try { Native.DestroyIcon(old.Handle); } catch { }
                old.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Tray icon create failed", ex);
        }
    }

    private static Icon CreateIcon(bool dark, Color dot)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        var fg = dark ? Color.White : Color.FromArgb(26, 26, 26);
        DrawBar(g, 4, 6, 24, 5, fg, 255);
        DrawBar(g, 4, 13, 17, 5, fg, 215);
        DrawBar(g, 4, 20, 11, 5, fg, 170);
        var border = dark ? Color.FromArgb(35, 37, 40) : Color.FromArgb(243, 243, 243);
        using var borderBrush = new SolidBrush(border);
        using var dotBrush = new SolidBrush(dot);
        g.FillEllipse(borderBrush, 19, 19, 13, 13);
        g.FillEllipse(dotBrush, 22, 22, 8, 8);

        IntPtr hIcon = bmp.GetHicon();
        var tmp = Icon.FromHandle(hIcon);
        var clone = (Icon)tmp.Clone();
        Native.DestroyIcon(hIcon);
        return clone;
    }

    private static void DrawBar(Graphics g, float x, float y, float w, float h, Color color, int alpha)
    {
        using var path = new GraphicsPath();
        float r = h / 2f;
        path.AddArc(x, y, h, h, 90, 180);
        path.AddArc(x + w - h, y, h, h, 270, 180);
        path.CloseFigure();
        using var brush = new SolidBrush(Color.FromArgb(alpha, color));
        g.FillPath(brush, path);
    }

    public void ShowBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (!_visible) return;
        try
        {
            _icon.ShowBalloonTip(5000, title, text, icon);
        }
        catch (Exception ex)
        {
            Log.Error("Balloon failed", ex);
        }
    }

    public void Dispose()
    {
        try
        {
            _icon.Visible = false;
            _visible = false;
            _icon.Dispose();
            if (_currentIcon != null)
            {
                try { Native.DestroyIcon(_currentIcon.Handle); } catch { }
                _currentIcon.Dispose();
            }
        }
        catch { }
    }
}
