using System.Globalization;
using System.Windows.Media;
using Limity.Models;

namespace Limity;

public static class QuotaColors
{
    public static Color Resolve(AppSettings settings, string severity, bool dark)
    {
        string? custom = severity switch
        {
            "low" => settings.ColorLow,
            "medium" => settings.ColorMedium,
            "full" => settings.ColorFull,
            "stopped" => settings.ColorStopped,
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(custom) && TryParseHex(custom, out var customColor))
            return customColor;

        return severity switch
        {
            "low" => dark ? Hex("#FF7B72") : Hex("#C42B1C"),
            "medium" => dark ? Hex("#F2C94C") : Hex("#9D5D00"),
            "full" => dark ? Hex("#6CCB5F") : Hex("#107C10"),
            "stopped" => dark ? Hex("#9AA0A6") : Hex("#7A7A7A"),
            "muted" => dark ? Color.FromArgb(0x8C, 255, 255, 255) : Hex("#8A8A8A"),
            "gray" => dark ? Hex("#9AA0A6") : Hex("#7A7A7A"),
            _ => dark ? Colors.White : Hex("#1A1A1A")
        };
    }

    public static SolidColorBrush Brush(AppSettings settings, string severity, bool dark)
    {
        var b = new SolidColorBrush(Resolve(settings, severity, dark));
        b.Freeze();
        return b;
    }

    public static string EffectiveHex(AppSettings settings, string severity, bool dark) =>
        ToHex(Resolve(settings, severity, dark));

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static bool TryParseHex(string? text, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length == 7 && uint.TryParse(s[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        if (s.Length == 9 && uint.TryParse(s[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
        {
            color = Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
            return true;
        }
        try
        {
            var c = ColorConverter.ConvertFromString(s);
            if (c is Color cc) { color = cc; return true; }
        }
        catch { }
        return false;
    }
}
