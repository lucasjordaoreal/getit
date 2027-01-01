using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using GetIt_App.Services;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Pickers;

namespace GetIt_App;

public sealed partial class SettingsPage : Page
{
    private readonly YtDlpUpdateService _ytDlpUpdater = new();
    private CancellationTokenSource? _pageLifetime;
    private YtDlpVersionStatus? _ytDlpStatus;
    private bool _isLoadingSettings = true;
    private bool _ytDlpBusy;
    private bool _ffmpegBusy;
    private bool _denoBusy;

    private bool _wide;

    public SettingsPage()
    {
        this.InitializeComponent();
        SizeChanged += (_, args) =>
        {
            var wide = args.NewSize.Width >= 810;
            if (wide == _wide) return;
            _wide = wide;
            VisualStateManager.GoToState(this, wide ? "WideSettingsLayout" : "CompactSettingsLayout", false);
            if (args.PreviousSize.Width > 0) Motion.Enter(Tools, 0, 12, 200);
        };
        this.Loaded += SettingsPage_Loaded;
        Unloaded += (_, _) =>
        {
            _pageLifetime?.Cancel();
            _pageLifetime?.Dispose();
            _pageLifetime = null;
        };
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoadingSettings = true;
        ThemeToggle.IsOn = ActualTheme == ElementTheme.Light;
        ThemeToggle.IsEnabled = MainPage.CurrentTheme != ElementTheme.Default;
        FollowWindows.IsChecked = !ThemeToggle.IsEnabled;
        AccentPicker.ItemsSource = Appearance.Choices;
        AccentPicker.SelectedIndex = 0;
        Motion.Track(CookiesCard);
        Motion.Track(UpdatesCard);
        Motion.Track(RuntimeCard);
        Motion.Track(AboutCard);
        Motion.Enter(AppearanceCard);
        Motion.Enter(MediaCard, delay: 18);
        Motion.Enter(CookiesCard, delay: 36);
        Motion.Enter(RuntimeCard, delay: 54);
#if DEBUG
        if (LayoutRegressionProbe.IsEnabled)
        {
            ThemeToggle.IsOn = ActualTheme == ElementTheme.Light;
            UpdateFfmpegFolderText("");
            UpdateDenoFolderText("");
            UpdateYouTubeCookies("");
            AppVersionText.Text = $"GetIt {AppInfo.CurrentVersion.ToString(3)}";
            return;
        }
#endif
        var settings = SettingsService.LoadSettings();
        ShowPersistenceNotice(SettingsService.LastLoadWarning, InfoBarSeverity.Warning);
        AccentPicker.SelectedIndex = Math.Max(0, Array.IndexOf(Appearance.Choices, settings.Accent));
        AppAutoUpdateToggle.IsOn = settings.IsAppAutoUpdateEnabled;
        YtDlpAutoUpdateToggle.IsOn = settings.IsYtDlpAutoUpdateEnabled;
        RestoreQueueToggle.IsOn = settings.RestoreQueueOnStartup;
        UpdateFfmpegFolderText(settings.FfmpegBinPath);
        UpdateDenoFolderText(settings.DenoBinPath);
        UpdateYouTubeCookies(settings.YouTubeCookiesPath);
        AppVersionText.Text = $"GetIt {AppInfo.CurrentVersion.ToString(3)}";
        _isLoadingSettings = false;
        _pageLifetime?.Cancel();
        _pageLifetime?.Dispose();
        _pageLifetime = new CancellationTokenSource();
        await CheckYtDlpStatusAsync(_pageLifetime.Token);
    }

    private void AppAutoUpdateToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoadingSettings && sender is ToggleSwitch toggle)
        {
            SaveSettings(settings => settings.IsAppAutoUpdateEnabled = toggle.IsOn);
        }
    }

    private void YtDlpAutoUpdateToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoadingSettings && sender is ToggleSwitch toggle)
        {
            SaveSettings(settings => settings.IsYtDlpAutoUpdateEnabled = toggle.IsOn);
        }
    }

    private void RestoreQueueToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoadingSettings && sender is ToggleSwitch toggle)
            SaveSettings(settings => settings.RestoreQueueOnStartup = toggle.IsOn);
    }

    private void SystemThemeChanged(object sender, RoutedEventArgs e)
    {
        ThemeToggle.IsEnabled = FollowWindows.IsChecked != true;
        if (ThemeToggle.IsEnabled) { ThemeToggle_Toggled(ThemeToggle, e); return; }
        if (!SaveSettings(settings => settings.Theme = null)) return;
        MainPage.CurrentTheme = ElementTheme.Default;
        if (XamlRoot.Content is FrameworkElement root) root.RequestedTheme = ElementTheme.Default;
        ThemeToggle.IsOn = ActualTheme == ElementTheme.Light;
    }

    private void AccentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoadingSettings && AccentPicker.SelectedItem is string name && SaveSettings(settings => settings.Accent = name))
            Appearance.Apply(name);
    }

    private void ThemeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isLoadingSettings && ThemeToggle.IsEnabled && sender is ToggleSwitch ts)
        {
            var newTheme = ts.IsOn ? ElementTheme.Light : ElementTheme.Dark;
            MainPage.CurrentTheme = newTheme;

            SaveSettings(settings => settings.Theme = newTheme == ElementTheme.Light ? "Light" : "Dark");

            if (this.XamlRoot?.Content is FrameworkElement rootElement)
            {
                rootElement.RequestedTheme = newTheme;
            }
        }
    }

    private bool SaveSettings(Action<AppSettings> update)
    {
        try
        {
            SettingsService.UpdateSettings(update);
            return true;
        }
        catch (JsonFilePersistenceException)
        {
            ShowPersistenceNotice(
                "Não foi possível salvar as configurações. O arquivo anterior foi preservado; verifique as permissões e o espaço disponível.",
                InfoBarSeverity.Error);
            return false;
        }
    }

    private void UpdateYouTubeCookies(string path)
    {
        YouTubeCookiesError.IsOpen = false;
        RemoveYouTubeCookiesButton.IsEnabled = !string.IsNullOrWhiteSpace(path);
        YouTubeCookiesText.Text = string.IsNullOrWhiteSpace(path)
            ? "Nenhum arquivo selecionado."
            : $"Arquivo usado nos links do YouTube: {Path.GetFileName(path)}";
    }

    private async void SelectYouTubeCookies_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".txt");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            YouTubeSession.Validate(file.Path);
            if (SaveSettings(settings => settings.YouTubeCookiesPath = file.Path))
                UpdateYouTubeCookies(file.Path);
        }
        catch (Exception ex)
        {
            YouTubeCookiesError.Message = ex is InvalidDataException ? ex.Message : "Não foi possível selecionar o arquivo de cookies.";
            YouTubeCookiesError.IsOpen = true;
        }
    }

    private void RemoveYouTubeCookies_Click(object sender, RoutedEventArgs e)
    {
        if (SaveSettings(settings => settings.YouTubeCookiesPath = string.Empty))
            UpdateYouTubeCookies(string.Empty);
    }

    private void ShowPersistenceNotice(string? message, InfoBarSeverity severity)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        PersistenceStatusInfoBar.Severity = severity;
        PersistenceStatusInfoBar.Message = message;
        PersistenceStatusInfoBar.IsOpen = true;
    }

    private void PersistenceStatusInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) =>
        SettingsService.AcknowledgeLoadWarning();

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e) => await DiagnoseAsync((Button)sender, false);

    private async void ExportDiagnostics(object sender, RoutedEventArgs e) => await DiagnoseAsync((Button)sender, true);

    private async Task DiagnoseAsync(Button button, bool export)
    {
        button.IsEnabled = false;
        DiagnosticsResult.Severity = InfoBarSeverity.Informational;
        DiagnosticsResult.Message = "Verificando o yt-dlp, FFmpeg, FFprobe, Deno e a sessão do YouTube…";
        DiagnosticsResult.IsOpen = true;
        try
        {
            var token = _pageLifetime?.Token ?? CancellationToken.None;
            var settings = SettingsService.LoadSettings();
            var path = DownloadService.ResolveBinPath();
            var messages = new System.Collections.Generic.List<string>();
            try { messages.Add($"yt-dlp {await _ytDlpUpdater.GetInstalledVersionAsync(token)}"); }
            catch (Exception error) when (error is not OperationCanceledException) { messages.Add("yt-dlp indisponível"); }
            var ff = await FfmpegEngineValidator.ValidateDirectoryAsync(
                string.IsNullOrWhiteSpace(settings.FfmpegBinPath) ? path : settings.FfmpegBinPath, token);
            var deno = await DenoEngineValidator.ValidateDirectoryAsync(
                string.IsNullOrWhiteSpace(settings.DenoBinPath) ? path : settings.DenoBinPath, token);
            messages.Add(ff.Count == 0 ? "FFmpeg e FFprobe disponíveis" : string.Join("\n", ff.Select(i => i.Reason)));
            messages.Add(deno.Count == 0 ? "Deno disponível" : string.Join("\n", deno.Select(i => i.Reason)));
            var ok = ff.Count == 0 && deno.Count == 0 && messages[0] != "yt-dlp indisponível";
            var cookieStatus = "sem arquivo";
            if (string.IsNullOrWhiteSpace(settings.YouTubeCookiesPath)) messages.Add("YouTube sem cookies configurados");
            else
            {
                try { await Task.Run(() => YouTubeSession.Validate(settings.YouTubeCookiesPath), token); cookieStatus = "legível"; messages.Add("Arquivo de cookies legível. Login não verificado."); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    cookieStatus = "indisponível ou inválido";
                    messages.Add("Selecione novamente um cookies.txt válido no formato Netscape ou remova o arquivo para testar sem sessão.");
                    ok = false;
                }
            }
            using var current = Process.GetCurrentProcess();
            var memory = current.WorkingSet64 / 1048576;
            messages.Add($"Interface pronta em {App.ReadyMilliseconds} ms · Memória em uso {memory} MiB");
            if (export)
            {
                var picker = new FileSavePicker { SuggestedFileName = "GetIt-diagnostico" };
                picker.FileTypeChoices.Add("Texto", new[] { ".txt" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
                var file = await picker.PickSaveFileAsync();
                if (file != null)
                {
                    // Only fixed messages and numeric values. Never include paths, URLs, logs or engine output.
                    var report = string.Join(Environment.NewLine, new[] {
                        $"GetIt {AppInfo.CurrentVersion.ToString(3)}", $"Windows {Environment.OSVersion.Version}",
                        $"Interface pronta em {App.ReadyMilliseconds} ms", $"Memória {memory} MiB",
                        messages[0] == "yt-dlp indisponível" ? "yt-dlp indisponível" : "yt-dlp disponível",
                        ff.Count == 0 ? "FFmpeg e FFprobe disponíveis" : "Problema em FFmpeg ou FFprobe",
                        deno.Count == 0 ? "Deno disponível" : "Problema no Deno",
                        $"Cookies do YouTube · {cookieStatus}"
                    });
                    await Windows.Storage.FileIO.WriteTextAsync(file, report);
                    messages.Add("Relatório salvo.");
                }
            }
            DiagnosticsResult.Severity = ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            DiagnosticsResult.Message = string.Join(Environment.NewLine, messages);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            DiagnosticsResult.Severity = InfoBarSeverity.Error;
            DiagnosticsResult.Message = ex.Message;
        }
        finally { button.IsEnabled = true; }
    }

    private async void SelectFfmpegFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_ffmpegBusy) return;

        var picker = new FolderPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads
        };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);

        try
        {
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            SetFfmpegBusy(true);
            FfmpegSettingsInfoBar.IsOpen = false;
            FfmpegSettingsInfoBar.Severity = InfoBarSeverity.Informational;
            FfmpegSettingsInfoBar.Message = "Verificando versões e encoders necessários…";
            FfmpegSettingsInfoBar.IsOpen = true;

            var issues = await FfmpegEngineValidator.ValidateDirectoryAsync(
                folder.Path, _pageLifetime?.Token ?? CancellationToken.None);
            if (issues.Count > 0)
            {
                FfmpegSettingsInfoBar.Severity = InfoBarSeverity.Error;
                FfmpegSettingsInfoBar.Message = string.Join(
                    Environment.NewLine, issues.Select(issue => $"{issue.Component}: {issue.Reason} ({issue.Path})"));
                return;
            }

            var fullPath = Path.GetFullPath(folder.Path);
            SettingsService.UpdateSettings(settings => settings.FfmpegBinPath = fullPath);
            UpdateFfmpegFolderText(fullPath);
            FfmpegSettingsInfoBar.Severity = InfoBarSeverity.Success;
            FfmpegSettingsInfoBar.Message = "FFmpeg e FFprobe foram validados e a configuração foi salva.";
        }
        catch (OperationCanceledException) when (_pageLifetime?.IsCancellationRequested == true) { }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Could not configure external FFmpeg");
            FfmpegSettingsInfoBar.Severity = InfoBarSeverity.Error;
            FfmpegSettingsInfoBar.Message = $"Não foi possível configurar FFmpeg/FFprobe: {exception.Message}";
        }
        finally
        {
            SetFfmpegBusy(false);
        }
    }

    private void ResetFfmpegFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_ffmpegBusy) return;
        try
        {
            SettingsService.UpdateSettings(settings => settings.FfmpegBinPath = string.Empty);
            UpdateFfmpegFolderText(string.Empty);
            FfmpegSettingsInfoBar.Severity = InfoBarSeverity.Informational;
            FfmpegSettingsInfoBar.Message = "A configuração personalizada foi removida. O GetIt voltará a procurar a engine nos locais automáticos.";
            FfmpegSettingsInfoBar.IsOpen = true;
        }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Could not reset external FFmpeg configuration");
            FfmpegSettingsInfoBar.Severity = InfoBarSeverity.Error;
            FfmpegSettingsInfoBar.Message = $"Não foi possível salvar a configuração: {exception.Message}";
            FfmpegSettingsInfoBar.IsOpen = true;
        }
    }

    private void UpdateFfmpegFolderText(string configuredPath)
    {
        FfmpegFolderText.Text = string.IsNullOrWhiteSpace(configuredPath)
            ? "Pasta configurada: automática (Engine\\Bin ou GETIT_ENGINE_BIN)"
            : $"Pasta configurada: {configuredPath}";
    }

    private void SetFfmpegBusy(bool busy)
    {
        _ffmpegBusy = busy;
        SelectFfmpegFolderButton.IsEnabled = !busy;
        ResetFfmpegFolderButton.IsEnabled = !busy;
        FfmpegProgressRing.IsActive = busy;
        FfmpegProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SelectDenoFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_denoBusy) return;

        var picker = new FolderPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads
        };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);

        try
        {
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            SetDenoBusy(true);
            DenoSettingsInfoBar.IsOpen = false;
            DenoSettingsInfoBar.Severity = InfoBarSeverity.Informational;
            DenoSettingsInfoBar.Message = "Verificando a versão do Deno…";
            DenoSettingsInfoBar.IsOpen = true;

            var issues = await DenoEngineValidator.ValidateDirectoryAsync(
                folder.Path, _pageLifetime?.Token ?? CancellationToken.None);
            if (issues.Count > 0)
            {
                DenoSettingsInfoBar.Severity = InfoBarSeverity.Error;
                DenoSettingsInfoBar.Message = string.Join(
                    Environment.NewLine, issues.Select(issue => $"{issue.Component}: {issue.Reason} ({issue.Path})"));
                return;
            }

            var fullPath = Path.GetFullPath(folder.Path);
            SettingsService.UpdateSettings(settings => settings.DenoBinPath = fullPath);
            UpdateDenoFolderText(fullPath);
            DenoSettingsInfoBar.Severity = InfoBarSeverity.Success;
            DenoSettingsInfoBar.Message = "Deno foi validado e configurado para os processos do yt-dlp.";
        }
        catch (OperationCanceledException) when (_pageLifetime?.IsCancellationRequested == true) { }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Could not configure external Deno");
            DenoSettingsInfoBar.Severity = InfoBarSeverity.Error;
            DenoSettingsInfoBar.Message = $"Não foi possível configurar Deno: {exception.Message}";
        }
        finally
        {
            SetDenoBusy(false);
        }
    }

    private void ResetDenoFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_denoBusy) return;
        try
        {
            SettingsService.UpdateSettings(settings => settings.DenoBinPath = string.Empty);
            UpdateDenoFolderText(string.Empty);
            DenoSettingsInfoBar.Severity = InfoBarSeverity.Informational;
            DenoSettingsInfoBar.Message = "A configuração personalizada foi removida. O GetIt usará Deno em Engine\\Bin ou o PATH herdado, se disponível.";
            DenoSettingsInfoBar.IsOpen = true;
        }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Could not reset external Deno configuration");
            DenoSettingsInfoBar.Severity = InfoBarSeverity.Error;
            DenoSettingsInfoBar.Message = $"Não foi possível salvar a configuração: {exception.Message}";
            DenoSettingsInfoBar.IsOpen = true;
        }
    }

    private void UpdateDenoFolderText(string configuredPath)
    {
        DenoFolderText.Text = string.IsNullOrWhiteSpace(configuredPath)
            ? "Pasta configurada: automática (Engine\\Bin ou PATH herdado)"
            : $"Pasta configurada: {configuredPath}";
    }

    private void SetDenoBusy(bool busy)
    {
        _denoBusy = busy;
        SelectDenoFolderButton.IsEnabled = !busy;
        ResetDenoFolderButton.IsEnabled = !busy;
        DenoProgressRing.IsActive = busy;
        DenoProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenThirdPartyLicenses_Click(object sender, RoutedEventArgs e)
    {
        var licenseDirectory = Path.Combine(AppContext.BaseDirectory, "Licenses");
        if (!Directory.Exists(licenseDirectory))
        {
            LicenseOpenStatusInfoBar.Severity = InfoBarSeverity.Error;
            LicenseOpenStatusInfoBar.Message = "A pasta de licenças de terceiros não foi encontrada.";
            LicenseOpenStatusInfoBar.IsOpen = true;
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{licenseDirectory}\"",
                UseShellExecute = true
            });
            LicenseOpenStatusInfoBar.IsOpen = false;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            AppLogger.LogException(exception, "Could not open third-party license documents");
            LicenseOpenStatusInfoBar.Severity = InfoBarSeverity.Error;
            LicenseOpenStatusInfoBar.Message = $"Não foi possível abrir os documentos de licença: {exception.Message}";
            LicenseOpenStatusInfoBar.IsOpen = true;
        }
    }

    private async void UpdateYtDlp_Click(object sender, RoutedEventArgs e)
    {
        if (_pageLifetime is not null) await CheckYtDlpStatusAsync(_pageLifetime.Token);
    }

    private async Task CheckYtDlpStatusAsync(CancellationToken cancellationToken)
    {
        if (_ytDlpBusy) return;
        SetYtDlpBusy(true);
        UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
        UpdateStatusInfoBar.Message = "Consultando a versão instalada e a versão mais recente…";
        UpdateStatusInfoBar.IsOpen = true;
        try
        {
            _ytDlpStatus = await _ytDlpUpdater.GetStatusAsync(cancellationToken, new Progress<string>(version =>
            {
                if (!cancellationToken.IsCancellationRequested) YtDlpInstalledVersionText.Text = $"yt-dlp instalado: {version}";
            }));
            if (cancellationToken.IsCancellationRequested) return;
            DisplayYtDlpStatus(_ytDlpStatus);
            var previousUpdate = YtDlpUpdateService.LastUpdateResult;
            if (previousUpdate?.Succeeded == true
                && YtDlpVersionPolicy.Compare(previousUpdate.Before.InstalledVersion, previousUpdate.After.InstalledVersion) is < 0
                && previousUpdate.After.InstalledVersion == _ytDlpStatus.InstalledVersion)
                UpdateStatusInfoBar.Message = $"{previousUpdate.Message} {_ytDlpStatus.Message}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Could not read yt-dlp versions");
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.Message = $"Não foi possível verificar o yt-dlp: {exception.Message}";
        }
        finally { SetYtDlpBusy(false); }
    }

    private async void InstallYtDlpUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_ytDlpBusy || _ytDlpStatus?.UpdateAvailable != true) return;
        SetYtDlpBusy(true);
        UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
        UpdateStatusInfoBar.Message = $"Atualizando yt-dlp {_ytDlpStatus.InstalledVersion} para {_ytDlpStatus.LatestVersion}…";
        try
        {
            // Navigation does not interrupt an executable replacement already requested by the user.
            var result = await _ytDlpUpdater.InstallUpdateAsync(_ytDlpStatus);
            _ytDlpStatus = result.After;
            if (!IsLoaded) return;
            DisplayYtDlpStatus(result.After);
            UpdateStatusInfoBar.Severity = result.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            UpdateStatusInfoBar.Message = result.Message;
        }
        catch (Exception exception)
        {
            AppLogger.LogException(exception, "Manual yt-dlp update failed");
            if (!IsLoaded) return;
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.Message = $"Não foi possível atualizar o yt-dlp: {exception.Message}";
        }
        finally { SetYtDlpBusy(false); }
    }

    private void DisplayYtDlpStatus(YtDlpVersionStatus status)
    {
        YtDlpInstalledVersionText.Text = $"yt-dlp instalado: {status.InstalledVersion ?? "não identificado"}";
        YtDlpLatestVersionText.Text = $"Última versão estável: {status.LatestVersion ?? "não foi possível consultar"}";
        InstallYtDlpUpdateButton.Visibility = status.UpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
        InstallYtDlpUpdateButton.Content = $"Atualizar para {status.LatestVersion}";
        UpdateStatusInfoBar.Severity = status.Error is not null ? InfoBarSeverity.Warning
            : status.UpdateAvailable ? InfoBarSeverity.Informational
            : status.IsUpToDate ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        UpdateStatusInfoBar.Message = status.Message;
        UpdateStatusInfoBar.IsOpen = true;
    }

    private void SetYtDlpBusy(bool busy)
    {
        _ytDlpBusy = busy;
        UpdateButton.IsEnabled = !busy;
        InstallYtDlpUpdateButton.IsEnabled = !busy;
        UpdateProgressRing.IsActive = busy;
        UpdateProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckAppUpdateButton.IsEnabled = false;
        AppUpdateProgressRing.IsActive = true;
        AppUpdateProgressRing.Visibility = Visibility.Visible;
        AppUpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
        AppUpdateStatusInfoBar.Message = "Verificando atualizações do GetIt...";
        AppUpdateStatusInfoBar.IsOpen = true;

        try
        {
            var release = await UpdateService.CheckForUpdatesAsync(_pageLifetime?.Token ?? CancellationToken.None);
            if (release == null)
            {
                AppUpdateStatusInfoBar.Severity = InfoBarSeverity.Success;
                AppUpdateStatusInfoBar.Message = $"O GetIt está atualizado (versão {AppInfo.CurrentVersion.ToString(3)}).";
                return;
            }

            _ = UpdateService.SelectInstaller(release);
            var version = GitHubReleaseUpdateClient.ParseStableVersionTag(release.TagName);

            AppUpdateStatusInfoBar.Severity = InfoBarSeverity.Success;
            AppUpdateStatusInfoBar.Message = $"Nova versão {version} encontrada. Confirme na janela para iniciar a instalação.";
            var dialog = new MotionDialog
            {
                Title = "Atualização disponível",
                Content = $"A versão {version} do GetIt está disponível. Deseja baixá-la e instalar agora?",
                PrimaryButtonText = "Atualizar",
                CloseButtonText = "Agora não",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await AppUpdateDownloadDialog.DownloadAndInstallAsync(
                    release,
                    XamlRoot,
                    _pageLifetime?.Token ?? CancellationToken.None);
                AppUpdateStatusInfoBar.Severity = InfoBarSeverity.Success;
                AppUpdateStatusInfoBar.Message = $"A instalação da versão {version} foi concluída.";
            }
        }
        catch (OperationCanceledException)
        {
            AppUpdateStatusInfoBar.Severity = InfoBarSeverity.Warning;
            AppUpdateStatusInfoBar.Message = "A atualização foi cancelada.";
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex, "Manual app update check failed");
            AppUpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            AppUpdateStatusInfoBar.Message = $"Não foi possível concluir a atualização do GetIt: {ex.Message}";
        }
        finally
        {
            AppUpdateProgressRing.IsActive = false;
            AppUpdateProgressRing.Visibility = Visibility.Collapsed;
            CheckAppUpdateButton.IsEnabled = true;
        }
    }
}
