using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace Limity;

/// <summary>
/// Provider marks used for account avatars. OmniRoute serves provider SVGs from
/// /providers/{id}.svg; we try to pull the OpenAI mark from the configured server
/// and fall back to a bundled copy when the request or SVG parsing fails.
/// </summary>
public static class ProviderIcons
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static ImageSource? _codex = LoadBundled();

    public static event Action? Changed;

    public static ImageSource? ForProvider(string provider) => provider switch
    {
        "codex" or "openai" or "chatgpt" => _codex,
        _ => null
    };

    private static ImageSource? LoadBundled()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/Assets/codex-avatar.png", UriKind.Absolute);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static async Task RefreshFromServerAsync(string serverUrl, CancellationToken ct = default)
    {
        try
        {
            var baseUrl = (serverUrl ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(baseUrl)) return;
            var svg = await Http.GetStringAsync(baseUrl + "/providers/chatgpt-logo-black.svg", ct);
            var doc = XDocument.Parse(svg);
            XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var data = doc.Descendants(ns + "path")
                .Select(p => (string?)p.Attribute("d"))
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .ToList();
            if (data.Count == 0) return;

            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var d in data) group.Children.Add(Geometry.Parse(d!));
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(Brushes.Black, null, group));
            var image = new DrawingImage(drawing);
            image.Freeze();
            _codex = image;
            Changed?.Invoke();
        }
        catch
        {
            // Bundled icon stays in place.
        }
    }
}
