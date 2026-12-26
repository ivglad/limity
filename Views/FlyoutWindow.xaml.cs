using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Limity.Models;
using Limity.Services;

namespace Limity.Views;

public partial class FlyoutWindow : Window
{
    public FlyoutViewModel ViewModel { get; } = new();

    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action? RetryRequested;
    public event Action? DashboardRequested;
    public event Action<string>? ProviderRequested;
    public event Action<string, string>? StrategyChangeRequested;
    public Func<bool, Task>? CodexFastModeChangeRequested;
    public event Action<AccountMoveRequest>? PriorityMoveRequested;
    public event Action? VisibilityChanged;

    private const double BaseWidth = 392;
    private readonly DispatcherTimer _countdown;
    private Rect _anchorPx;
    private bool _rightAligned;
    private bool _hasAnchor;
    private double _savedScrollOffset;
    private bool _restoreScroll;
    public bool IsDark { get; private set; } = true;

    public FlyoutWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
        ApplyFontSettings();
        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 20);

        _countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) => ViewModel.Tick();

        SourceInitialized += (_, _) =>
        {
            WindowEffects.MakeToolWindow(this, noActivate: false);
            WindowEffects.ApplyBackdrop(this, IsDark, BackdropKind.Acrylic);
        };
        Deactivated += (_, _) => { if (IsVisible) Hide(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _countdown.Start(); else _countdown.Stop();
            VisibilityChanged?.Invoke();
        };
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.ContentRebuilding += OnContentRebuilding;
        SizeChanged += (_, _) => { if (IsVisible) Reposition(); };
    }

    private void OnContentRebuilding()
    {
        if (!IsVisible) return;
        _savedScrollOffset = BodyScroll.VerticalOffset;
        _restoreScroll = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FlyoutViewModel.IsRefreshing))
            UpdateRefreshAnimation();
        else if (e.PropertyName == nameof(FlyoutViewModel.ContentVersion) && _restoreScroll)
        {
            _restoreScroll = false;
            double offset = _savedScrollOffset;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (IsVisible)
                    BodyScroll.ScrollToVerticalOffset(Math.Min(offset, BodyScroll.ScrollableHeight));
            }));
        }
    }

    private void UpdateRefreshAnimation()
    {
        if (ViewModel.IsRefreshing)
        {
            var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            RefreshRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
            RefreshGlyph.Opacity = 0.95;
        }
        else
        {
            RefreshRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            RefreshRotate.Angle = 0;
            RefreshGlyph.Opacity = 1;
        }
    }

    public void ApplyTheme(bool dark)
    {
        IsDark = dark;
        WindowEffects.ApplyBackdrop(this, dark, BackdropKind.Acrylic);
    }

    public void ApplyFontSettings()
    {
        double width = Math.Round(BaseWidth * UiFont.Scale);
        if (Math.Abs(Width - width) > 0.5) Width = width;
        if (BodyScroll != null)
        {
            double maxHeight = Math.Min(UiFont.Size(440),
                Math.Max(220, SystemParameters.WorkArea.Height - UiFont.Size(170)));
            BodyScroll.MaxHeight = maxHeight;
        }
        if (IsVisible) Reposition();
    }

    public void WarmUp()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            if (hwnd != IntPtr.Zero)
            {
                WindowEffects.MakeToolWindow(this, noActivate: false);
                WindowEffects.ApplyBackdrop(this, IsDark, BackdropKind.Acrylic);
            }
            MeasureContentHeight();
        }
        catch { }
    }

    private double MeasureContentHeight()
    {
        if (Content is FrameworkElement root)
        {
            root.Measure(new Size(Width, double.PositiveInfinity));
            if (root.DesiredSize.Height > 0) return root.DesiredSize.Height;
        }
        return ActualHeight > 0 ? ActualHeight : 360;
    }

    private double GetDpiScale()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            double dpi = Native.GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96.0;
        }
        var dpiInfo = VisualTreeHelper.GetDpi(this);
        return dpiInfo.DpiScaleX > 0 ? dpiInfo.DpiScaleX : 1;
    }

    private (double Left, double Top) ComputePosition(double w, double h)
    {
        double scale = GetDpiScale();
        double aLeft = _anchorPx.Left / scale;
        double aTop = _anchorPx.Top / scale;
        double aRight = _anchorPx.Right / scale;
        var work = SystemParameters.WorkArea;
        double left = _rightAligned ? aRight - w : aLeft;
        left = Math.Max(work.Left + 8, Math.Min(left, work.Right - w - 8));
        double top = aTop - 8 - h;
        if (top < work.Top + 8) top = Math.Max(work.Top + 8, Math.Min(aTop + 8, work.Bottom - h - 8));
        return (left, top);
    }

    public void ShowAt(Rect anchorPx, bool rightAligned)
    {
        _anchorPx = anchorPx;
        _rightAligned = rightAligned;
        _hasAnchor = true;
        if (!IsVisible)
        {
            double h = MeasureContentHeight();
            var pos = ComputePosition(Width, h);
            Left = pos.Left;
            Top = pos.Top;
            Show();
            UpdateLayout();
        }
        Reposition();
        Topmost = true;
        Activate();
    }

    public void HideFlyout()
    {
        if (IsVisible) Hide();
    }

    private void Reposition()
    {
        if (!_hasAnchor) return;
        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : MeasureContentHeight();
        var pos = ComputePosition(w, h);
        if (Math.Abs(Left - pos.Left) > 0.5) Left = pos.Left;
        if (Math.Abs(Top - pos.Top) > 0.5) Top = pos.Top;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsRefreshing) return;
        RefreshRequested?.Invoke();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void InfoAction_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentInfoActionKind == "settings") SettingsRequested?.Invoke();
        else RetryRequested?.Invoke();
    }

    private void Account_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AccountCardVM vm })
            ProviderRequested?.Invoke(vm.Provider);
    }

    private void Strategy_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: ProviderGroupVM group } element) return;
        var menu = RoutingUi.BuildMenu(
            group.ProviderId,
            group.Routing,
            value => StrategyChangeRequested?.Invoke(group.ProviderId, value));
        menu.PlacementTarget = element;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void CodexFastMode_Loaded(object sender, RoutedEventArgs e)
    {
        var host = (ContentControl)sender;
        // A data template can inherit its initial context before its event handlers are connected.
        if (host.Content == null) UpdateCodexFastMode(host, host.DataContext);
    }

    private void CodexFastMode_ContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdateCodexFastMode((ContentControl)sender, e.NewValue);

    private void UpdateCodexFastMode(ContentControl host, object? context)
    {
        if (context is ProviderGroupVM { ProviderId: "codex" } group && group.Routing.CodexServiceMode is { } mode)
        {
            host.Content = RoutingUi.BuildCodexFastModeSwitch(mode, group.CanManageRouting,
                enabled => CodexFastModeChangeRequested?.Invoke(enabled) ?? Task.CompletedTask);
            host.Visibility = Visibility.Visible;
        }
        else
        {
            host.Content = null;
            host.Visibility = Visibility.Collapsed;
        }
    }

    private void PriorityUp_Click(object sender, RoutedEventArgs e) => MovePriority(sender, above: true, e);
    private void PriorityDown_Click(object sender, RoutedEventArgs e) => MovePriority(sender, above: false, e);

    private void MovePriority(object sender, bool above, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: AccountCardVM vm }) return;
        var target = above ? vm.UpTargetId : vm.DownTargetId;
        if (!string.IsNullOrEmpty(target))
            PriorityMoveRequested?.Invoke(new AccountMoveRequest(vm.Provider, vm.Id, target, above));
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e) => DashboardRequested?.Invoke();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            if (!ViewModel.IsRefreshing) RefreshRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            SettingsRequested?.Invoke();
            e.Handled = true;
        }
    }
}
