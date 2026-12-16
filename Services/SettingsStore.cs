using System.IO;
using System.Text.Json;
using Limity.Models;

namespace Limity.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string Dir => Log.Dir;
    public string SettingsPath => Path.Combine(Dir, "settings.json");
    public string CachePath => Path.Combine(Dir, "cache.json");

    public AppSettings Load()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (s != null) return Normalize(s);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load settings", ex);
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts));
            File.Move(tmp, SettingsPath, true);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save settings", ex);
        }
    }

    public PersistedCache? LoadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            return JsonSerializer.Deserialize<PersistedCache>(File.ReadAllText(CachePath), JsonOpts);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to load cache", ex);
            return null;
        }
    }

    public void SaveCache(PersistedCache cache)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = CachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache, JsonOpts));
            File.Move(tmp, CachePath, true);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save cache", ex);
        }
    }

    private static AppSettings Normalize(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.AppName)) s.AppName = "Limity";
        s.AppName = s.AppName.Replace("\r", " ").Replace("\n", " ").Trim();
        if (s.AppName.Length > 40) s.AppName = s.AppName[..40].Trim();
        if (string.IsNullOrWhiteSpace(s.ServerUrl)) s.ServerUrl = "http://localhost:20128";
        s.ServerUrl = s.ServerUrl.Trim().TrimEnd('/');
        if (!AppSettings.RefreshOptions.Contains(s.RefreshIntervalSeconds))
        {
            // Migrate old 30s setting and any unknown value to 1 minute.
            s.RefreshIntervalSeconds = 60;
        }
        if (s.LowQuotaThreshold is < 1 or > 100) s.LowQuotaThreshold = 20;
        if (s.FullThresholdPercent is < 1 or > 100) s.FullThresholdPercent = 50;
        if (s.LowQuotaThreshold >= s.FullThresholdPercent)
        {
            if (s.LowQuotaThreshold >= 100) { s.LowQuotaThreshold = 99; s.FullThresholdPercent = 100; }
            else s.FullThresholdPercent = Math.Min(100, s.LowQuotaThreshold + 1);
        }
        s.Language = Loc.Normalize(s.Language);
        s.FontFamily = (s.FontFamily ?? "").Trim();
        if (s.FontFamily.Length > 120) s.FontFamily = s.FontFamily[..120].Trim();
        s.FontSizePercent = UiFont.NormalizePercent(s.FontSizePercent);
        if (s.Theme is not ("system" or "dark" or "light")) s.Theme = "system";
        if (s.StripPosition is not ("auto" or "left" or "right")) s.StripPosition = "auto";
        s.ColorLow = NormalizeHex(s.ColorLow);
        s.ColorMedium = NormalizeHex(s.ColorMedium);
        s.ColorFull = NormalizeHex(s.ColorFull);
        s.ColorStopped = NormalizeHex(s.ColorStopped);
        s.HiddenAccounts ??= new();
        s.AccountAliases ??= new();
        s.HiddenAccounts = s.HiddenAccounts.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        s.AccountAliases = s.AccountAliases
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
        return s;
    }

    private static string NormalizeHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return QuotaColors.TryParseHex(value.Trim(), out var c) ? QuotaColors.ToHex(c) : "";
    }
}
