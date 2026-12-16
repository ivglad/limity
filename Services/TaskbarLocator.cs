using Microsoft.Win32;
using System.Text;
using System.Windows.Forms;

namespace Limity.Services;

public sealed record TaskbarLayout(
    IntPtr Handle, int Left, int Top, int Width, int Height,
    int? TrayLeft, int? LeftWidgetRight, bool Centered, bool IsBottom)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

public static class TaskbarLocator
{
    private static readonly HashSet<string> SkipClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TrayNotifyWnd", "TrayDummySearchControl", "Windows.UI.Composition.DesktopWindowContentBridge",
        "Windows.UI.Core.CoreWindow", "Windows.UI.Input.InputSite.WindowClass", "ReBarWindow32",
        "Start", "MSTaskSwWClass", "MSTaskListWClass", "ToolbarWindow32", "ScrollBar", "SysPager",
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TaskListThumbnailWnd", "ForegroundStaging",
        "MultitaskingViewFrame", "XamlExplorerHostIslandWindow", "NativeHWNDHost"
    };

    private static bool _centered = true;
    private static DateTimeOffset _centeredReadAt = DateTimeOffset.MinValue;

    private static bool ReadCentered()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _centeredReadAt < TimeSpan.FromSeconds(10)) return _centered;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            if (key?.GetValue("TaskbarAl") is int al) _centered = al != 0;
        }
        catch { }
        _centeredReadAt = now;
        return _centered;
    }

    public static TaskbarLayout? GetLayout(IntPtr ignoreHwnd = default)
    {
        var shell = Native.FindWindow("Shell_TrayWnd", null);
        if (shell == IntPtr.Zero) return null;
        if (!Native.GetWindowRect(shell, out var tb) || tb.Width <= 0 || tb.Height <= 0) return null;
        if (!Native.IsWindowVisible(shell)) return null;

        // Only horizontal taskbars (bottom or top)
        if (tb.Width < tb.Height * 3) return null;

        int? trayLeft = null;
        var tray = Native.FindWindowEx(shell, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var tr) && tr.Width > 0)
            trayLeft = tr.Left;

        int? widgetRight = null;
        var child = Native.GetWindow(shell, Native.GW_CHILD);
        var sbClass = new StringBuilder(128);
        while (child != IntPtr.Zero)
        {
            if (child != ignoreHwnd && Native.IsWindowVisible(child))
            {
                sbClass.Clear();
                Native.GetClassName(child, sbClass, sbClass.Capacity);
                var cls = sbClass.ToString();
                if (!SkipClasses.Contains(cls) && Native.GetWindowRect(child, out var r))
                {
                    bool insideVertically = r.Top >= tb.Top - 2 && r.Bottom <= tb.Bottom + 2;
                    bool onLeft = r.Left >= tb.Left - 2 && r.Right <= tb.Left + tb.Width / 2;
                    if (insideVertically && onLeft && r.Width >= 16 && r.Width <= 700 && r.Height >= 8 && r.Height <= tb.Height)
                    {
                        if (!widgetRight.HasValue || r.Right > widgetRight.Value) widgetRight = r.Right;
                    }
                }
            }
            child = Native.GetWindow(child, Native.GW_HWNDNEXT);
        }

        bool centered = ReadCentered();

        bool isBottom = tb.Top + tb.Height / 2 > Screen.PrimaryScreen?.Bounds.Height / 2;
        return new TaskbarLayout(shell, tb.Left, tb.Top, tb.Width, tb.Height, trayLeft, widgetRight, centered, isBottom);
    }

    public static bool IsFullscreenAppActive()
    {
        try
        {
            if (Native.SHQueryUserNotificationState(out var q) == 0)
            {
                if (q is 2 or 4) return true; // QUNS_BUSY / QUNS_PRESENTATION_MODE
                if (q == 3) return true;      // QUNS_RUNNING_D3D_FULL_SCREEN
            }
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            var shell = Native.FindWindow("Shell_TrayWnd", null);
            if (fg == shell) return false;
            var sb = new StringBuilder(128);
            Native.GetClassName(fg, sb, sb.Capacity);
            var cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
            if (!Native.GetWindowRect(fg, out var r)) return false;
            var screen = Screen.FromHandle(fg).Bounds;
            // Physical-pixel comparison; Screen.Bounds is scaled if DPI-unaware, so compare with tolerance.
            return r.Width >= screen.Width - 2 && r.Height >= screen.Height - 2;
        }
        catch
        {
            return false;
        }
    }
}
