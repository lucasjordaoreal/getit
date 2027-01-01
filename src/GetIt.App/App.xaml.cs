using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Threading.Tasks;
using GetIt_App.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace GetIt_App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// The main application window. Use <c>App.Window</c> from any class that needs
    /// the window reference (for dialogs, pickers, interop, etc.).
    /// </summary>
    public static Window Window { get; private set; } = null!;

    /// <summary>
    /// The UI thread dispatcher. Use <c>App.DispatcherQueue</c> to marshal calls
    /// to the UI thread. Fully qualified to avoid CS0104 ambiguity with
    /// <see cref="Windows.System.DispatcherQueue"/>.
    /// </summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    /// <summary>
    /// The native window handle (HWND). Use for file pickers,
    /// <c>DataTransferManager</c>, and any WinRT interop that requires
    /// <c>InitializeWithWindow</c>.
    /// </summary>
    public static nint WindowHandle =>
        WinRT.Interop.WindowNative.GetWindowHandle(Window);

    private static readonly System.Diagnostics.Stopwatch Startup = new();
    internal static long ReadyMilliseconds { get; private set; }
    internal static void MarkReady()
    {
        if (!Startup.IsRunning) return;
        Startup.Stop();
        ReadyMilliseconds = Startup.ElapsedMilliseconds;
    }

    public App()
    {
        Startup.Start();
        InitializeComponent();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        Window = new MainWindow();
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Window.Activate();
    }

    private static async Task RunYtDlpAutoUpdateAsync()
    {
        try
        {
            var updater = new YtDlpUpdateService();
            await updater.UpdateAsync();
        }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Automatic yt-dlp update failed");
        }
    }

    internal static void OnMainWindowReady(AppSettings settings)
    {
        if (settings.IsYtDlpAutoUpdateEnabled)
        {
            _ = Task.Run(RunYtDlpAutoUpdateAsync);
        }
        if (settings.IsAppAutoUpdateEnabled)
        {
            _ = ((App)Current).CheckForAppUpdatesAsync();
        }
    }

    private async Task CheckForAppUpdatesAsync()
    {
        try
        {
            var release = await UpdateService.CheckForUpdatesAsync();
            if (release == null)
            {
                return;
            }

            _ = UpdateService.SelectInstaller(release);
            var version = GitHubReleaseUpdateClient.ParseStableVersionTag(release.TagName);

            var dialog = new MotionDialog
            {
                Title = "Atualização disponível",
                Content = $"A versão {version} do GetIt está disponível. Deseja baixá-la e instalar agora?",
                PrimaryButtonText = "Atualizar",
                CloseButtonText = "Agora não",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = ((FrameworkElement)Window.Content).XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await AppUpdateDownloadDialog.DownloadAndInstallAsync(release, dialog.XamlRoot);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex, "Automatic app update check failed");
            var dialog = new MotionDialog
            {
                Title = "Não foi possível atualizar o GetIt",
                Content = $"A atualização não foi instalada. {ex.Message}",
                CloseButtonText = "Continuar usando o GetIt",
                XamlRoot = ((FrameworkElement)Window.Content).XamlRoot
            };
            await dialog.ShowAsync();
        }
    }
}
