using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GetIt_App;

public sealed partial class MainWindow : Window
{
    private const int PreferredWindowWidth = 1200;
    private const int PreferredWindowHeight = 800;
    private const int MinimumWindowWidth = 800;
    private const int MinimumWindowHeight = 560;
    private bool _navigationInitialized;
    private uint _configuredDpi;
    private MainPage? _downloadPage;
    private Services.WindowsDownloadStatus? _status;

    public MainWindow()
    {
        this.InitializeComponent();
        Motion.Observe(WindowRoot);
        Rail.SizeChanged += (_, _) => PositionIndicator(false);
        WindowRoot.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(HighlightPointer), true);
        var paste = new KeyboardAccelerator { Key = Windows.System.VirtualKey.V, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        paste.Invoked += async (_, args) =>
        {
            if (_downloadPage is not { } page || !page.ViewModel.CanAcceptLinks ||
                FocusManager.GetFocusedElement(WindowRoot.XamlRoot) is TextBox or RichEditBox or PasswordBox) return;
            args.Handled = true;
            DownloadsTab.IsChecked = true;
            await page.PasteLinkAsync();
        };
        WindowRoot.KeyboardAccelerators.Add(paste);
        Motion.MotionDisabled += FinishResize;
        ExtendsContentIntoTitleBar = true;
        ConfigureWindow();
        AppWindow.Changed += AppWindow_Changed;
        RootFrame.Navigated += (_, args) =>
        {
            if (args.Content is MainPage page && !ReferenceEquals(_downloadPage, page))
            {
                _status?.Dispose();
                _downloadPage = page;
                _status = new Services.WindowsDownloadStatus(this, page.ViewModel);
            }
        };
        Closed += async (_, _) =>
        {
            Motion.MotionDisabled -= FinishResize;
            Motion.Detach();
            _status?.Dispose();
            AppWindow.Changed -= AppWindow_Changed;
            if (_downloadPage is not null)
                await _downloadPage.ViewModel.ShutdownAsync();
        };
    }

    private void ConfigureWindow()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;

        presenter.IsResizable = true;
        presenter.IsMaximizable = true;
        presenter.IsMinimizable = true;

        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var scale = dpi / 96d;
        _configuredDpi = dpi;
        SetPreferredMinimumSize(presenter, scale);
        var minimumWidth = (int)Math.Round(MinimumWindowWidth * scale);
        var minimumHeight = (int)Math.Round(MinimumWindowHeight * scale);

        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var margin = (int)Math.Ceiling(32 * scale);
        var width = Math.Min((int)Math.Round(PreferredWindowWidth * scale), Math.Max(minimumWidth, workArea.Width - margin));
        var height = Math.Min((int)Math.Round(PreferredWindowHeight * scale), Math.Max(minimumHeight, workArea.Height - margin));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        var size = AppWindow.Size;
        AppWindow.Move(new Windows.Graphics.PointInt32(
            workArea.X + Math.Max(0, (workArea.Width - size.Width) / 2),
            workArea.Y + Math.Max(0, (workArea.Height - size.Height) / 2)));
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (dpi == _configuredDpi || sender.Presenter is not OverlappedPresenter presenter)
            return;

        _configuredDpi = dpi;
        SetPreferredMinimumSize(presenter, dpi / 96d);
    }

    private static void SetPreferredMinimumSize(OverlappedPresenter presenter, double scale)
    {
        // The presenter uses physical pixels; convert the minimum XAML size from DIPs.
        presenter.PreferredMinimumWidth = (int)Math.Round(MinimumWindowWidth * scale);
        presenter.PreferredMinimumHeight = (int)Math.Round(MinimumWindowHeight * scale);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    private const int CompactWidth = 68;
    private const int FullWidth = 200;
    private bool _expanded;
    private bool? _userChoice;
    private int _section;
    private Storyboard? _resize;

    private void Shell_Loaded(object sender, RoutedEventArgs e)
    {
        if (_navigationInitialized) return;
        _navigationInitialized = true;
        SetExpanded(WindowRoot.ActualWidth >= 1040, false);
        DownloadsTab.IsChecked = true;
#if DEBUG
        if (LayoutRegressionProbe.IsEnabled) _ = LayoutRegressionProbe.RunAsync(this, RootFrame);
#endif
    }

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_navigationInitialized) return;
        var width = e.NewSize.Width;
        var expanded = width >= 910 && (_userChoice ?? width >= 1040);
        if (_expanded != expanded) SetExpanded(expanded, true);
    }

    private void ToggleMenu(object sender, RoutedEventArgs e)
    {
        _userChoice = !_expanded;
        SetExpanded(!_expanded, true);
    }

    private void Shell_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || !_expanded || e.Handled) return;
        ToggleMenu(MenuToggle, e);
        e.Handled = true;
    }

#if DEBUG
    internal void ProbeRail(bool expanded) => SetExpanded(expanded, true);
#endif

    private void FinishResize() => SetExpanded(_expanded, false);

    private void SetExpanded(bool expanded, bool animate)
    {
        _expanded = expanded;
        var current = Rail.Width;
        _resize?.Stop();
        _resize = null;
        var target = expanded ? FullWidth : CompactWidth;
        if (!animate || !Motion.Enabled || Math.Abs(current - target) < 1)
        {
            Rail.Width = target;
            return;
        }
        Rail.Width = current;
        // Rebase on the interpolated width, including when Esc interrupts expansion.
        var duration = (expanded ? 260 : 195) * Math.Abs(target - current) / (FullWidth - CompactWidth);
        var width = new DoubleAnimation
        {
            From = current,
            To = target,
            EnableDependentAnimation = true,
            Duration = TimeSpan.FromMilliseconds(duration),
            EasingFunction = new CubicEase { EasingMode = expanded ? EasingMode.EaseOut : EasingMode.EaseIn },
            FillBehavior = FillBehavior.HoldEnd
        };
        Storyboard.SetTarget(width, Rail);
        Storyboard.SetTargetProperty(width, "Width");
        var resize = new Storyboard { Children = { width } };
        _resize = resize;
        resize.Completed += (_, _) =>
        {
            if (!ReferenceEquals(resize, _resize)) return;
            _resize = null;
            resize.Stop();
            Rail.Width = target;
        };
        resize.Begin();
    }

    private void PositionIndicator(bool animate)
    {
        var tab = SettingsTab.IsChecked == true ? SettingsTab : HistoryTab.IsChecked == true ? HistoryTab : DownloadsTab;
        if (tab.ActualHeight <= 0 || Rail.ActualHeight <= 0) return;
        var center = tab.TransformToVisual(Rail).TransformPoint(new Windows.Foundation.Point(0, tab.ActualHeight / 2)).Y;
        var top = Math.Max(0, center - Rail.Padding.Top - NavIndicator.Height / 2);
        var delta = NavIndicator.Margin.Top - top;
        NavIndicator.Margin = new Thickness(0, top, 0, 0);
        if (animate && Math.Abs(delta) > 0.5) Motion.Enter(NavIndicator, 0, (float)Math.Clamp(delta, -22, 22), 175);
    }

    private void HighlightPointer(object sender, PointerRoutedEventArgs e)
    {
        if (!Motion.Enabled || e.OriginalSource is not DependencyObject node) return;
        while (node is UIElement && node is not Button)
            node = VisualTreeHelper.GetParent(node);
        if (node is not Button { IsEnabled: true } button || VisualTreeHelper.GetChildrenCount(button) == 0 ||
            VisualTreeHelper.GetChild(button, 0) is not Grid { Name: "Face" } face || face.Children.Count < 2 ||
            face.Children[1] is not Border { Name: "Highlight" } edge || NavIndicator.Background is not SolidColorBrush accent) return;
        if (edge.BorderBrush is not LinearGradientBrush light)
        {
            light = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute };
            foreach (var offset in new double[] { 0, 0.5, 1 }) light.GradientStops.Add(new GradientStop { Offset = offset });
            edge.BorderBrush = light;
        }
        var point = e.GetCurrentPoint(button).Position;
        light.StartPoint = new Windows.Foundation.Point(point.X - 64, 0);
        light.EndPoint = new Windows.Foundation.Point(point.X + 64, 0);
        var color = accent.Color;
        color.A = 35;
        light.GradientStops[0].Color = light.GradientStops[2].Color = color;
        color.A = 175;
        light.GradientStops[1].Color = color;
    }

    internal void QueueAgain(string url)
    {
        DownloadsTab.IsChecked = true;
        if (_downloadPage is not { } page) return;
        var existing = page.ViewModel.DownloadQueue.FirstOrDefault(item =>
            Services.MediaUrlPolicy.QueueKey(item.Url) == Services.MediaUrlPolicy.QueueKey(url));
        if (existing != null)
        {
            if (existing.IsDownloadComplete) existing.PrepareAnotherDownloadCommand.Execute(null);
            else page.ViewModel.InputError = "Este link já está na fila.";
            if (page.FindName("QueueList") is ListView list) list.ScrollIntoView(existing);
            return;
        }
        page.ViewModel.Url = url;
        if (page.ViewModel.CanAddUrl) page.ViewModel.AddUrlCommand.Execute(null);
    }

    private void PageSelected(object sender, RoutedEventArgs e)
    {
        var next = ReferenceEquals(sender, SettingsTab) ? 2 : ReferenceEquals(sender, HistoryTab) ? 1 : 0;
        var type = next == 2 ? typeof(SettingsPage) : next == 1 ? typeof(HistoryPage) : typeof(MainPage);
        if (RootFrame.CurrentSourcePageType == type) return;
        var direction = Math.Sign(next - _section);
        _section = next;
        PositionIndicator(RootFrame.Content != null);
        RootFrame.Navigate(type, null, new SuppressNavigationTransitionInfo());
        if (RootFrame.Content is not Page page) return;
        Motion.Track(page);
        Motion.Enter(page, 16 * direction, direction == 0 ? 12 : 0, 190);
    }

    public void NavigateToSettings() => SettingsTab.IsChecked = true;
}
