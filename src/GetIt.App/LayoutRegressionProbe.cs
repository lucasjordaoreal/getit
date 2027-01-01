#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using GetIt_App.Models;
using GetIt_App.Services;
using GetIt_App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GetIt_App;

/// <summary>
/// Opt-in, debug-only regression check against the actual measured WinUI tree.
/// It uses synthetic metadata and never invokes a download or clipboard operation.
/// </summary>
internal static class LayoutRegressionProbe
{
    private const double Tolerance = 0.75;
    public static bool IsEnabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GETIT_LAYOUT_CHECK_DIRECTORY"));
    private static readonly NoIoDownloadService Startup = new();
    internal static IDownloadService StartupService => Startup;

    public static async Task RunAsync(MainWindow window, Frame frame)
    {
        if (!IsEnabled) return;
        var outputDirectory = Path.GetFullPath(Environment.GetEnvironmentVariable("GETIT_LAYOUT_CHECK_DIRECTORY")!);
        var report = new ProbeReport();
        MainPageViewModel? viewModel = null;
        DownloadItemViewModel[] originalQueue = Array.Empty<DownloadItemViewModel>();
        string? originalFolder = null;
        var originalDownloading = false;
        var originalCancelling = false;
        var fakeService = new NoIoDownloadService();
        try
        {
            Directory.CreateDirectory(outputDirectory);
            Application.Current.UnhandledException += (_, error) =>
                File.WriteAllText(Path.Combine(outputDirectory, "exception.txt"), error.Message + Environment.NewLine + error.Exception);
            await SettleAsync(frame);
            var page = frame.Content as MainPage ?? throw new InvalidOperationException("The download page is not loaded.");
            viewModel = page.ViewModel;
            originalQueue = viewModel.DownloadQueue.ToArray();
            originalFolder = viewModel.DownloadFolder;
            originalDownloading = viewModel.IsDownloadingAll;
            originalCancelling = viewModel.IsCancelling;
            if (originalDownloading || originalQueue.Any(item => item.IsDownloading || item.IsFetching))
                throw new InvalidOperationException("The probe refuses to interrupt an existing operation.");

            var input = Descendants<TextBox>(page).Single(control => control.Name == "UrlTextBox");
            var paste = Descendants<Button>(page).Single(control => control.Name == "PasteButton");
            var add = FindButton(page, viewModel.AddUrlCommand);
            var healthThread = await Startup.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            report.Check("startup/diagnostics-off-ui-thread", healthThread != Environment.CurrentManagedThreadId);
            report.Check("startup/clipboard-ready-during-diagnostics", viewModel.IsClipboardMonitoringActive);
            report.Check("startup/link-ready-during-diagnostics", input.IsEnabled && paste.IsEnabled && paste.ActualWidth > 0);
            var pendingHealth = viewModel.RefreshEngineHealthAsync();
            input.Text = string.Empty;
            await SettleAsync(page);
            report.Check("add/empty-input-disabled", !add.IsEnabled);
            var caption = Descendants<TextBlock>(add).Single(text => text.Text == "Adicionar");
            report.Check("add/caption-fits-button", Contains(Measure(add, page), Measure(caption, page)));
            input.Text = "https://example.invalid/video";
            await SettleAsync(page);
            report.Check("add/link-enables-button", add.IsEnabled && add.Command.CanExecute(null));
            report.Check("startup/diagnostic-still-pending", !pendingHealth.IsCompleted);
            Startup.Result.TrySetResult("Ferramenta ausente");
            await pendingHealth;
            await SettleAsync(page);
            report.Check("startup/one-diagnostic", Startup.HealthCalls == 1);
            report.Check("startup/inline-warning", viewModel.EngineStatusVisibility == Visibility.Visible &&
                paste.IsEnabled && input.Text == "https://example.invalid/video");
            viewModel.EngineStatusMessage = string.Empty;
            input.Text = "endereço inválido";
            await SettleAsync(page);
            add.Command.Execute(null);
            report.Check("add/invalid-link-feedback", !string.IsNullOrWhiteSpace(viewModel.InputError));
            report.Check("add/invalid-link-not-enqueued", viewModel.DownloadQueue.Count == originalQueue.Length);
            input.Text = string.Empty;
            await SettleAsync(page);

            // Exercise the real Add command against an in-memory metadata provider.
            var metadataService = new SyntheticMetadataService();
            var commandModel = new MainPageViewModel(metadataService, new AppSettings { RestoreQueueOnStartup = false, IsAutoPasteEnabled = false });
            try
            {
                commandModel.Url = "https://example.invalid/video";
                commandModel.AddUrlCommand.Execute(null);
                await SettleAsync(page);
                report.Check("add/valid-link-enqueued", commandModel.DownloadQueue.Count == 1);
                report.Check("add/metadata-loaded", commandModel.DownloadQueue.Single().Metadata?.Title == "Vídeo de teste");
                report.Check("add/input-cleared", commandModel.Url.Length == 0 && !commandModel.CanAddUrl);
                commandModel.Url = "https://example.invalid/video";
                commandModel.AddUrlCommand.Execute(null);
                report.Check("add/duplicate-rejected", commandModel.DownloadQueue.Count == 1 && commandModel.InputError.Length > 0);
                report.Check("add/single-metadata-request", metadataService.Calls == 1);
                var single = commandModel.DownloadQueue.Single();
                single.SetEdit("Teste", 2, 4);
                commandModel.RemoveItems(new[] { single });
                commandModel.Undo();
                report.Check("queue/undo-retains-edit", commandModel.DownloadQueue.Single() == single && single.ClipEnd == 4);
                commandModel.Compact = true;
                report.Check("queue/compact", single.FormatVisibility == Visibility.Collapsed);
                single.Hold(true);
                report.Check("queue/compact-resume", !commandModel.CanStartDownloads && single.FormatVisibility == Visibility.Visible);
                single.Hold(false);
                report.Check("queue/unhold", commandModel.CanStartDownloads);
                await CheckLiveQueue(report, outputDirectory);
            }
            finally { await commandModel.ShutdownAsync(); }

            viewModel.DownloadQueue.Clear();
            viewModel.DownloadFolder = @"C:\Downloads";
            await SettleAsync(page);
            var root = (FrameworkElement)window.Content;
            root.RequestedTheme = page.RequestedTheme = ElementTheme.Dark;
            await SettleAsync(page);
            await CaptureAsync(window, outputDirectory, "downloads");
            viewModel.DownloadFolder = @"G:\" + string.Concat(Enumerable.Repeat("pasta-com-nome-muito-comprido\\", 80));
            var item = new DownloadItemViewModel("https://example.invalid/layout-check", fakeService);
            item.AvailableFormats.Add(new VideoFormat
            {
                FormatId = "synthetic-1080",
                Height = 1080,
                Width = 1920,
                Resolution = "1920x1080",
                Fps = 60,
                VideoCodec = "h264",
                AudioCodec = "none"
            });
            item.SelectedFormat = item.AvailableFormats[0];
            viewModel.DownloadQueue.Add(item);

            var baselines = new Dictionary<string, Bounds>();
            Bounds? footerBaseline = null;
            foreach (var titleLength in new[] { 1, 512, 2048 })
            {
                item.StatusMessage = new string('S', 3000);
                item.Speed = "123.45 MB/s";
                item.Eta = "12:34:56";
                foreach (var state in new[] { "completed", "pending", "downloading", "analysis-error", "download-error", "download-conflict" })
                {
                    item.Metadata = state == "analysis-error" ? null
                        : new VideoMetadata { Id = "synthetic", Title = new string('W', titleLength), Thumbnail = string.Empty };
                    item.IsError = state is "analysis-error" or "download-error" or "download-conflict";
                    item.HasFileConflict = state == "download-conflict";
                    item.DownloadedFolderPath = @"C:\GetIt-layout-probe";
                    viewModel.IsDownloadingAll = false;
                    item.IsDownloading = false;
                    item.IsQueueLocked = false;
                    item.IsDownloadComplete = state == "completed";
                    if (state == "downloading")
                    {
                        viewModel.IsDownloadingAll = true;
                        item.IsQueueLocked = true;
                        item.IsDownloading = true;
                        item.Progress = 63;
                    }
                    await SettleAsync(page);
                    var list = Descendants<ListView>(page).Single(element => ReferenceEquals(element.ItemsSource, viewModel.DownloadQueue));
                    var viewport = Measure(list, page);
                    var pageBounds = new Bounds(0, 0, page.ActualWidth, page.ActualHeight);
                    var sample = new ProbeSample { State = state, TitleLength = titleLength, Page = pageBounds, QueueViewport = viewport };
                    report.Samples.Add(sample);
                    var actions = new (string Name, ICommand Command, bool ExpectedVisible)[]
                    {
                        ("another-format", item.PrepareAnotherDownloadCommand, state == "completed"),
                        ("show-in-folder", item.OpenLocationCommand, state == "completed"),
                        ("retry-analysis", item.RetryAnalysisCommand, state == "analysis-error"),
                        ("retry-download", item.RetryDownloadCommand, state == "download-error"),
                        ("save-another-copy", item.SaveAnotherCopyCommand, state == "download-conflict"),
                        ("remove", item.RemoveCommand, true)
                    };
                    foreach (var action in actions)
                    {
                        var button = FindButton(page, action.Command);
                        var visible = button.Visibility == Visibility.Visible;
                        report.Check($"{titleLength}/{state}/{action.Name}/visibility", visible == action.ExpectedVisible);
                        if (!action.ExpectedVisible) continue;
                        var bounds = Measure(button, page);
                        sample.Actions[action.Name] = bounds;
                        report.Check($"{titleLength}/{state}/{action.Name}/inside-window", Contains(pageBounds, bounds));
                        report.Check($"{titleLength}/{state}/{action.Name}/inside-queue", Contains(viewport, bounds));
                        report.Check($"{titleLength}/{state}/{action.Name}/nonzero-size", bounds.Width >= 30 && bounds.Height >= 30);
                        if (baselines.TryGetValue(action.Name, out var baseline))
                            report.Check($"{titleLength}/{state}/{action.Name}/fixed-position", SameBounds(baseline, bounds));
                        else baselines[action.Name] = bounds;
                    }
                    var footerButton = FindButton(page, state == "downloading" ? viewModel.CancelAllCommand : viewModel.DownloadAllCommand);
                    var footer = Measure(footerButton, page);
                    sample.FooterAction = footer;
                    report.Check($"{titleLength}/{state}/footer/visible", footerButton.Visibility == Visibility.Visible);
                    report.Check($"{titleLength}/{state}/footer/inside-window", Contains(pageBounds, footer));
                    if (footerBaseline is not null)
                        report.Check($"{titleLength}/{state}/footer/fixed-slot", SameBounds(footerBaseline, footer));
                    else footerBaseline = footer;
                    var folderButton = FindButton(page, viewModel.ChangeFolderCommand);
                    var pause = FindButton(page, viewModel.TogglePauseCommand);
                    var active = state == "downloading";
                    report.Check($"{titleLength}/{state}/footer/change-folder", (folderButton.Visibility == Visibility.Visible) == !active);
                    report.Check($"{titleLength}/{state}/footer/pause", (pause.Visibility == Visibility.Visible) == active);
                    var secondary = Measure(active ? pause : folderButton, page);
                    report.Check($"{titleLength}/{state}/footer/secondary", Contains(pageBounds, secondary) &&
                        secondary.X + secondary.Width <= footer.X && Math.Abs(secondary.Y - footer.Y) <= Tolerance);
                    if (active)
                    {
                        var bars = Descendants<ProgressBar>(page).Where(b => b.ActualWidth > 0 && b.Visibility == Visibility.Visible).ToArray();
                        report.Check($"{titleLength}/single-progress-in-queue", bars.Length == 1 && Descendants<ProgressBar>(list).Contains(bars[0]));
                        report.Check($"{titleLength}/pause", pause.IsEnabled && pause.Content as string == "Pausar");
                        viewModel.IsPaused = true;
                        report.Check($"{titleLength}/resume", pause.Content as string == "Retomar" && viewModel.QueueSummary.Contains("pausada"));
                        viewModel.IsPaused = false;
                    }
                    report.Check($"{titleLength}/{state}/no-horizontal-overflow", list.ActualWidth <= page.ActualWidth + Tolerance);
                }
            }

            item.Metadata = new VideoMetadata { Id = "synthetic", Title = "Viagem pela costa", DurationString = "04:32", Thumbnail = string.Empty };
            item.IsError = false;
            item.HasFileConflict = false;
            item.StatusMessage = "Download em andamento";
            item.Eta = "00:18";
            item.Speed = "4,8 MB/s";
            item.Progress = 63;
            viewModel.DownloadFolder = @"C:\Downloads";
            viewModel.IsDownloadingAll = item.IsDownloading = item.IsQueueLocked = true;
            await SettleAsync(page);
            await CaptureAsync(window, outputDirectory, "queue");
            await CheckNavigationAsync(window, frame, page, outputDirectory, report);
            report.Check("navigation/queue-intact", viewModel.DownloadQueue.Single() == item && item.IsDownloading);
            viewModel.IsDownloadingAll = false;
            item.IsDownloading = false;
            item.IsQueueLocked = false;
            var nextItem = new DownloadItemViewModel("https://example.invalid/second", fakeService);
            viewModel.DownloadQueue.Add(nextItem);
            await SettleAsync(page);
            viewModel.DownloadQueue.Remove(item);
            await SettleAsync(page);
            var queue = (ListView)page.FindName("QueueList");
            report.Check("motion/queue-reflow", queue.ContainerFromIndex(0) is ListViewItem row &&
                Measure(row, page).Y <= Measure(queue, page).Y + 12);
            viewModel.DownloadQueue.Clear();
            await SettleAsync(page);
            var emptyStart = FindButton(page, viewModel.DownloadAllCommand);
            var emptyBounds = Measure(emptyStart, page);
            report.Check("empty-queue/start-stays-visible", emptyStart.Visibility == Visibility.Visible && !emptyStart.IsEnabled);
            report.Check("empty-queue/footer-fixed-slot", footerBaseline is not null && SameBounds(footerBaseline, emptyBounds));
            report.Check("no-download-service-calls", fakeService.Calls == 0);
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                report.Window = new WindowRules(presenter.IsResizable, presenter.IsMaximizable, presenter.IsMinimizable,
                    window.AppWindow.ClientSize.Width, window.AppWindow.ClientSize.Height);
                report.Check("window/can-resize", presenter.IsResizable);
                report.Check("window/can-maximize", presenter.IsMaximizable);
                report.Check("window/can-minimize", presenter.IsMinimizable);
                report.Check("window/minimum-size-configured",
                    presenter.PreferredMinimumWidth >= 700 && presenter.PreferredMinimumHeight >= 500);
                CheckLinkActions(page, report, "normal");
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
                    presenter.PreferredMinimumWidth ?? 800, presenter.PreferredMinimumHeight ?? 560));
                await SettleAsync(page);
                CheckLinkActions(page, report, "minimum");
                viewModel.EngineStatusMessage = string.Empty;
                await SettleAsync(page);
                await CaptureAsync(window, outputDirectory, "compact");
                await CheckNavigationAsync(window, frame, page, outputDirectory, report, true);
            }
            else report.Check("window/overlapped-presenter", false);
        }
        catch (Exception exception)
        {
            report.Error = exception.ToString();
            report.Check("probe-completed-without-exception", false);
        }
        finally
        {
            if (viewModel is not null)
            {
                viewModel.IsDownloadingAll = false;
                viewModel.IsCancelling = false;
                foreach (var item in viewModel.DownloadQueue) { item.IsDownloading = false; item.IsQueueLocked = false; }
                viewModel.DownloadQueue.Clear();
                foreach (var item in originalQueue) viewModel.DownloadQueue.Add(item);
                if (originalFolder is not null) viewModel.DownloadFolder = originalFolder;
                viewModel.IsDownloadingAll = originalDownloading;
                viewModel.IsCancelling = originalCancelling;
            }
            report.FinishedAt = DateTimeOffset.Now;
            try
            {
                Directory.CreateDirectory(outputDirectory);
                await File.WriteAllTextAsync(Path.Combine(outputDirectory, "layout-regression.json"),
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            }
            finally { window.Close(); }
        }
    }

    private static async Task CheckNavigationAsync(MainWindow window, Frame frame, MainPage page,
        string directory, ProbeReport report, bool compact = false)
    {
        var root = (FrameworkElement)window.Content;
        var suffix = compact ? "-compact" : "";
        var rail = (Grid)root.FindName("Rail");
        var initialMotion = Motion.Enabled;
        var indicator = (Border)root.FindName("NavIndicator");
        var accent = (SolidColorBrush)indicator.Background;
        Appearance.Apply("Coral");
        report.Check("theme/switch-accent" + suffix, accent.Color.R is 0xFF or 0xA8);
        Appearance.Apply("Menta");
        report.Check("theme/restore-accent" + suffix, accent.Color.R is 0x63 or 0x00);
        var dialog = new MotionDialog
        {
            XamlRoot = root.XamlRoot,
            Title = "Opções de download",
            Content = "Teste de interrupção",
            CloseButtonText = "Cancelar"
        };
        if (compact) Motion.SetEnabled(false);
        var result = dialog.ShowAsync().AsTask();
        await Task.Delay(90);
        report.Check("dialog/scale-tracks" + suffix, dialog.ScaleTracks >= 4);
        dialog.Hide();
        report.Check("dialog/interrupt" + suffix,
            await result.WaitAsync(TimeSpan.FromSeconds(4)) == ContentDialogResult.None);
        if (!compact)
        {
            Motion.SetEnabled(false);
            window.ProbeRail(false);
            report.Check("motion/instant-collapse", rail.Width == 68);
            window.ProbeRail(true);
            report.Check("motion/instant-expand", rail.Width == 200);
            window.ProbeRail(false);
            Motion.SetEnabled(initialMotion);
            window.ProbeRail(true);
            await Task.Delay(85);
            var before = rail.Width;
            window.ProbeRail(false);
            report.Check("motion/interrupt", !initialMotion || Math.Abs(rail.Width - before) < 1);
            await Task.Delay(45);
            Motion.SetEnabled(false);
            report.Check("motion/reduced-mid-transition", rail.Width == 68);
            Motion.SetEnabled(initialMotion);
            await SettleAsync(rail);
            report.Check("motion/collapsed", rail.Width == 68);
            window.ProbeRail(root.ActualWidth >= 1040);
            await SettleAsync(rail);
        }
        root.RequestedTheme = compact ? ElementTheme.Dark : ElementTheme.Light;
        ((RadioButton)root.FindName("HistoryTab")).IsChecked = true;
        await SettleAsync(frame);
        var history = (HistoryPage)frame.Content;
        var player = (Border)history.FindName("PlayerPane");
        var list = (ListView)history.FindName("HistoryList");
        report.Check("history/layout" + suffix, player.ActualWidth > 0 && list.ActualHeight > 0 &&
            Grid.GetRow(player) == (history.ActualWidth >= 760 ? 0 : 1));
        await CaptureAsync(window, directory, "history" + suffix);
        var grid = (GridView)history.FindName("HistoryGrid");
        var tiles = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)history.FindName("Tiles");
        tiles.IsChecked = true;
        ((TextBox)history.FindName("HistorySearchBox")).Text = "costa";
        await SettleAsync(history);
        report.Check("history/grid" + suffix, grid.Visibility == Visibility.Visible && grid.Items.Count == 1);
        await CaptureAsync(window, directory, "tiles" + suffix);
        tiles.IsChecked = false;
        ((TextBox)history.FindName("HistorySearchBox")).Text = "xyz";
        await SettleAsync(history);
        report.Check("history/search" + suffix, list.Visibility == Visibility.Collapsed);
        window.NavigateToSettings();
        await SettleAsync(frame);
        var settings = (SettingsPage)frame.Content;
        var tools = (StackPanel)settings.FindName("Tools");
        report.Check("settings/columns" + suffix, Grid.GetColumn(tools) == (settings.ActualWidth >= 810 ? 1 : 0));
        report.Check("settings/buttons-fit" + suffix, Descendants<Button>(settings)
            .Where(b => b.ActualWidth > 0).All(b => Measure(b, settings).X + b.ActualWidth <= settings.ActualWidth + Tolerance));
        await CaptureAsync(window, directory, "settings" + suffix);
        if (!compact)
        {
            var width = frame.Width;
            frame.Width = 720;
            await SettleAsync(frame);
            report.Check("settings/resize-compact", Grid.GetColumn(tools) == 0);
            frame.Width = width;
            await SettleAsync(frame);
            report.Check("settings/resize-back", Grid.GetColumn(tools) == (settings.ActualWidth >= 810 ? 1 : 0));
        }
        ((RadioButton)root.FindName("DownloadsTab")).IsChecked = true;
        await SettleAsync(frame);
        report.Check("navigation/downloads-preserved" + suffix, ReferenceEquals(frame.Content, page));
        report.Check("navigation/downloads-visible" + suffix,
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(page).Opacity > 0.99);
        Motion.SetEnabled(initialMotion);
    }

    private static async Task CaptureAsync(MainWindow window, string directory, string name)
    {
        if (Environment.GetEnvironmentVariable("GETIT_LAYOUT_SNAPSHOTS") != "1") return;
        var image = new RenderTargetBitmap();
        await image.RenderAsync(window.Content);
        var buffer = await image.GetPixelsAsync();
        using var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer);
        var data = new byte[buffer.Length];
        reader.ReadBytes(data);
        using var file = File.Create(Path.Combine(directory, name + ".png"));
        using var stream = file.AsRandomAccessStream();
        var png = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        png.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)image.PixelWidth,
            (uint)image.PixelHeight, 96, 96, data);
        await png.FlushAsync();
    }

    private static void CheckLinkActions(MainPage page, ProbeReport report, string size)
    {
        var preset = Measure((ComboBox)page.FindName("LinkPreset"), page);
        var right = preset.X + preset.Width;
        report.Check($"{size}/preset/width", preset.Width >= 160);
        foreach (var name in new[] { "BatchButton", "PlaylistButton", "OptionsButton" })
        {
            var button = (Button)page.FindName(name);
            var bounds = Measure(button, page);
            var content = Measure((StackPanel)button.Content, page);
            report.Check($"{size}/{name}/gap", Math.Abs(bounds.X - right - 8) <= Tolerance);
            report.Check($"{size}/{name}/baseline", Math.Abs(bounds.Y + bounds.Height - preset.Y - preset.Height) <= Tolerance);
            report.Check($"{size}/{name}/center", Contains(bounds, content) &&
                Math.Abs(bounds.X + bounds.Width / 2 - content.X - content.Width / 2) <= Tolerance &&
                Math.Abs(bounds.Y + bounds.Height / 2 - content.Y - content.Height / 2) <= Tolerance);
            right = bounds.X + bounds.Width;
            report.Check($"{size}/{name}/fit", right <= page.ActualWidth && bounds.Height == 32);
        }
    }

    private static async Task SettleAsync(FrameworkElement element)
    {
        element.UpdateLayout();
        await Task.Delay(300);
        element.UpdateLayout();
    }

    private static Button FindButton(DependencyObject root, ICommand command) =>
        Descendants<Button>(root).SingleOrDefault(button => ReferenceEquals(button.Command, command))
        ?? throw new InvalidOperationException("An expected action button was not realized in the visual tree.");

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T matching) yield return matching;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static Bounds Measure(FrameworkElement element, FrameworkElement reference)
    {
        var rectangle = element.TransformToVisual(reference).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return new Bounds(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);
    }

    private static bool Contains(Bounds outer, Bounds inner) =>
        inner.X >= outer.X - Tolerance && inner.Y >= outer.Y - Tolerance &&
        inner.X + inner.Width <= outer.X + outer.Width + Tolerance &&
        inner.Y + inner.Height <= outer.Y + outer.Height + Tolerance;

    private static bool SameBounds(Bounds expected, Bounds actual) =>
        Math.Abs(expected.X - actual.X) <= Tolerance && Math.Abs(expected.Y - actual.Y) <= Tolerance &&
        Math.Abs(expected.Width - actual.Width) <= Tolerance && Math.Abs(expected.Height - actual.Height) <= Tolerance;

    private sealed class NoIoDownloadService : IDownloadService, IDownloadEngineHealthProvider
    {
        public readonly TaskCompletionSource<int> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<string?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int HealthCalls;
        public Task<string?> GetEngineProblemAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref HealthCalls);
            Started.TrySetResult(Environment.CurrentManagedThreadId);
            return Result.Task.WaitAsync(cancellationToken);
        }

        public int Calls { get; private set; }
        public Task<VideoMetadata?> FetchMetadataAsync(string url, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("Network access is not allowed in the layout probe.");
        }
        public Task<string?> DownloadAsync(string url, string formatId, bool isAudioOnly, string audioFormat, string audioBitrate,
            string videoExt, string downloadDir, IProgress<DownloadProgressInfo> progress, CancellationToken cancellationToken = default,
            bool overwriteExistingFiles = false, string? titleHint = null, bool saveAsNewCopy = false, string? companionId = null, TransferPlan? plan = null)
        {
            Calls++;
            throw new InvalidOperationException("Downloads are not allowed in the layout probe.");
        }
    }

    private static async Task CheckLiveQueue(ProbeReport report, string folder)
    {
        var fake = new SyntheticMetadataService { AllowSimulatedTransfers = true };
        async Task<DownloadItemViewModel> Create(string name)
        {
            var entry = new DownloadItemViewModel("https://example.invalid/" + name, fake);
            await entry.FetchMetadataAsync();
            return entry;
        }
        var a = await Create("a");
        var b = await Create("b");
        var c = await Create("c");
        var queue = new List<DownloadItemViewModel> { a, b };
        var service = new DownloadQueueService();
        var job = service.DownloadAllAsync(queue, folder, 1);
        async Task WaitForCount(int count)
        {
            for (int i = 0; i < 150 && fake.Order.Count < count; i++) await Task.Delay(20);
            if (fake.Order.Count < count) throw new InvalidOperationException($"Transfer {count} was not dispatched.");
        }
        try
        {
            await WaitForCount(1);
            service.SetPaused(true);
            queue.Insert(1, c);
            a.Hold(true);
            await Task.Delay(75);
            report.Check("queue/pause-releases-slot", !a.IsDownloading && a.IsHeld && fake.Order.Count == 1);
            service.SetPaused(false);
            await WaitForCount(2);
            report.Check("queue/live-add-and-reorder", fake.Order[1] == c.Url && !b.IsDownloading);
            a.Hold(false);
            service.Request(a);
            c.StopItem();
            await WaitForCount(3);
            report.Check("queue/prioritized-resume", fake.Order[2] == a.Url && c.SkipRun);
            a.StopItem();
            await WaitForCount(4);
            report.Check("queue/cancel-one-continues", fake.Order[3] == b.Url);
        }
        finally
        {
            service.CancelAll(queue);
            await job.WaitAsync(TimeSpan.FromSeconds(3));
        }
        report.Check("queue/stopped", queue.All(i => !i.IsDownloading && !i.IsError));
    }

    private sealed class SyntheticMetadataService : IDownloadService
    {
        public bool AllowSimulatedTransfers { get; init; }
        public List<string> Order { get; } = [];
        public int Calls { get; private set; }
        public Task<VideoMetadata?> FetchMetadataAsync(string url, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<VideoMetadata?>(new VideoMetadata
            {
                Id = "synthetic",
                Title = "Vídeo de teste",
                Thumbnail = string.Empty,
                Formats = new List<VideoFormat> { new() { FormatId = "test", Height = 1080, Resolution = "1920x1080", VideoCodec = "h264", AudioCodec = "aac" } }
            });
        }
        public Task<string?> DownloadAsync(string url, string formatId, bool isAudioOnly, string audioFormat, string audioBitrate,
            string videoExt, string downloadDir, IProgress<DownloadProgressInfo> progress, CancellationToken cancellationToken = default,
            bool overwriteExistingFiles = false, string? titleHint = null, bool saveAsNewCopy = false, string? companionId = null, TransferPlan? plan = null)
        {
            if (!AllowSimulatedTransfers) throw new InvalidOperationException("Downloads are not allowed in the Add command check.");
            Order.Add(url);
            var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));
            return pending.Task;
        }
    }

    private sealed class ProbeReport
    {
        public bool Passed => Error is null && Checks.Count > 0 && Checks.All(check => check.Passed);
        public DateTimeOffset FinishedAt { get; set; }
        public string? Error { get; set; }
        public WindowRules? Window { get; set; }
        public List<ProbeSample> Samples { get; } = new();
        public List<ProbeCheck> Checks { get; } = new();
        public void Check(string name, bool passed) => Checks.Add(new ProbeCheck(name, passed));
    }
    private sealed class ProbeSample
    {
        public string State { get; init; } = string.Empty;
        public int TitleLength { get; init; }
        public Bounds? Page { get; init; }
        public Bounds? QueueViewport { get; init; }
        public Dictionary<string, Bounds> Actions { get; } = new();
        public Bounds? FooterAction { get; set; }
    }
    private sealed record ProbeCheck(string Name, bool Passed);
    private sealed record Bounds(double X, double Y, double Width, double Height);
    private sealed record WindowRules(bool CanResize, bool CanMaximize, bool CanMinimize, int ClientWidth, int ClientHeight);
}
#endif
