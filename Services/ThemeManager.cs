using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using Limity.Models;

namespace Limity.Services;

public sealed class ThemeManager : IDisposable
{
    private string _setting = "system";
    public bool IsDark { get; private set; } = true;
    public bool SystemDark { get; private set; } = true;
    public event Action<bool>? ThemeChanged;

    public ThemeManager()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void Apply(string setting, bool raiseEvent = true)
    {
        _setting = string.IsNullOrWhiteSpace(setting) ? "system" : setting;
        SystemDark = ReadSystemTaskbarDark();
        bool dark = _setting switch
        {
            "dark" => true,
            "light" => false,
            _ => ReadSystemDark()
        };
        bool changed = dark != IsDark;
        IsDark = dark;
        SwapResources(dark);
        if (raiseEvent && changed) ThemeChanged?.Invoke(dark);
        else if (raiseEvent) ThemeChanged?.Invoke(dark);
    }

    private static bool ReadSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var v = key?.GetValue("AppsUseLightTheme");
            if (v is int i) return i == 0;
        }
        catch { }
        return true;
    }

    /// <summary>Taskbar color follows the Windows "system mode" setting.</summary>
    private static bool ReadSystemTaskbarDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var v = key?.GetValue("SystemUsesLightTheme");
            if (v is int i) return i == 0;
        }
        catch { }
        return ReadSystemDark();
    }

    /// <summary>Apply user color overrides on top of the active theme dictionary.</summary>
    public void ApplyPalette(AppSettings settings)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        SetOverride(res, "SeverityLowBrush", settings.ColorLow);
        SetOverride(res, "SeverityMediumBrush", settings.ColorMedium);
        SetOverride(res, "SeverityFullBrush", settings.ColorFull);
        SetOverride(res, "SeverityStoppedBrush", settings.ColorStopped);
    }

    private static void SetOverride(ResourceDictionary res, string key, string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && QuotaColors.TryParseHex(hex, out var color))
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[key] = brush;
        }
        else
        {
            res.Remove(key);
        }
    }

    private static void SwapResources(bool dark)
    {
        var app = Application.Current;
        if (app == null) return;
        var uri = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count == 0) merged.Add(dict);
        else merged[0] = dict;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var sysTaskbar = ReadSystemTaskbarDark();
            bool dark = _setting switch
            {
                "dark" => true,
                "light" => false,
                _ => ReadSystemDark()
            };
            if (dark == IsDark && sysTaskbar == SystemDark) return;
            bool appChanged = dark != IsDark;
            SystemDark = sysTaskbar;
            IsDark = dark;
            if (appChanged) SwapResources(dark);
            ThemeChanged?.Invoke(dark);
        });
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
