using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GetIt_App.Services;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Xaml;

namespace GetIt_App.ViewModels;

public class AudioBitrate
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public enum PlaylistInputChoice
{
    Cancel,
    AddVideoOnly,
    SelectPlaylistVideos
}

public sealed record PlaylistInputSelection(PlaylistInputChoice Choice, IReadOnlyList<int> SelectedPositions);

public partial class MainPageViewModel : ObservableObject
{
    private readonly IDownloadService _downloadService;
    private readonly IPlaylistPreviewService? _playlistPreviewService;
    private readonly DownloadQueueService _queueService;
    private readonly DownloadQueuePersistenceService _queuePersistenceService;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcherQueue;
    private readonly HashSet<DownloadItemViewModel> _observedItems = new();
    private string _lastClipboardText = string.Empty;
    internal bool IsClipboardMonitoringActive { get; private set; }
    private bool _isClipboardSubscribed;
    private bool _isReadingClipboard;
    private bool _isInitializing = true;
    private bool _isShuttingDown;
    private bool _queueRestoreInitialized;
    private bool _queuePersistenceReady;
    private CancellationTokenSource? _queueSaveDebounce;
    private CancellationTokenSource? _playlistPreviewCts;
    private TaskCompletionSource? _playlistPreviewFinished;
    private Task _queueSaveTask = Task.CompletedTask;
    private readonly CancellationTokenSource _healthLifetime = new();
    private Task _healthCheck = Task.CompletedTask;
    private TaskCompletionSource? _queueOperationFinished;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddUrl))]
    [NotifyCanExecuteChangedFor(nameof(AddUrlCommand))]
    public partial string Url { get; set; } = string.Empty;

    public ObservableCollection<DownloadItemViewModel> DownloadQueue { get; } = new();
    public IReadOnlyList<DownloadPresetOption> AvailableDownloadPresets => DownloadPresetPolicy.Options;
    public Func<PlaylistPreview, bool, Task<PlaylistInputSelection>>? PlaylistSelectionRequested { get; set; }

    [ObservableProperty]
    public partial DownloadPresetOption? SelectedDownloadPreset { get; set; } = DownloadPresetPolicy.Options[0];

    public DownloadOptions Options { get; private set; } = new();
    private bool _applying;
    private int _completedAtStart;
    private int _completedNow;
    private bool _interrupted;
    private bool _pendingProgress;
    public string? NotificationFile { get; private set; }
    private long _started;
    private DownloadItemViewModel? _lastEdited;
    public event Action<string>? Finished;

    public void SetOptions(DownloadOptions options, bool applyAll, bool persist = true)
    {
        options.Normalize();
        _applying = true;
        try
        {
            Options = options;
            _lastEdited = null;
            var preset = options.Format switch
            {
                "MP4" => DownloadPreset.VideoMp4,
                "MP3" when options.Bitrate == "320" => DownloadPreset.AudioMp3,
                "FLAC" => DownloadPreset.AudioFlac,
                _ => DownloadPreset.Custom
            };
            SelectedDownloadPreset = AvailableDownloadPresets.First(p => p.Preset == preset);
            if (applyAll)
                foreach (var item in DownloadQueue.Where(i => !i.IsDownloadComplete))
                    item.ApplyDefaults(options);
            if (persist) SaveOptions();
        }
        finally { _applying = false; }
    }

    private void SaveOptions()
    {
        try { SettingsService.UpdateSettings(settings => settings.Downloads = Options); }
        catch (JsonFilePersistenceException) { InputError = "Não foi possível salvar as preferências."; }
    }

    partial void OnSelectedDownloadPresetChanged(DownloadPresetOption? value)
    {
        if (_applying || _isInitializing || value is null || value.Preset == DownloadPreset.Custom) return;
        var defaults = DownloadPresetPolicy.GetDefaults(value.Preset);
        Options.Format = defaults.Format.ToString().ToUpperInvariant();
        if (defaults.AudioBitrate != null) Options.Bitrate = defaults.AudioBitrate;
        _lastEdited = null;
        SaveOptions();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseText))]
    [NotifyPropertyChangedFor(nameof(TransferSummary))]
    [NotifyPropertyChangedFor(nameof(QueueSummary))]
    public partial bool IsPaused { get; set; }
    public string PauseText => IsPaused ? "Retomar" : "Pausar";

    [RelayCommand]
    private void TogglePause()
    {
        if (!IsDownloadingAll || IsCancelling || _downloadService is not DownloadService service) return;
        if (IsPaused) service.Transfers.Resume();
        else service.Transfers.Pause();
        IsPaused = service.Transfers.Paused;
        _queueService.SetPaused(IsPaused);
    }

    public double TotalProgress => DownloadQueue.Count == 0 ? 0 :
        DownloadQueue.Average(i => i.IsDownloadComplete ? 100 : i.IsDownloading ? Math.Clamp(i.Progress, 0, 99) : 0);

    public string TransferSummary
    {
        get
        {
            if (IsPaused) return "Fila pausada · conversões em andamento podem terminar";
            var speed = 0d;
            foreach (var item in DownloadQueue.Where(i => i.IsDownloading))
            {
                var parts = item.Speed.Split(' ');
                if (parts.Length == 2 && double.TryParse(parts[0], out var value))
                    speed += value * (parts[1] switch { "GB/s" => 1000, "MB/s" => 1, "KB/s" => .001, _ => .000001 });
            }
            var percent = TotalProgress;
            var baseline = 100d * _completedAtStart / Math.Max(1, DownloadQueue.Count);
            var eta = "";
            if (percent > baseline + 0.1 && percent < 100)
            {
                var seconds = (Environment.TickCount64 - _started) / 1000d * (100 - percent) / (percent - baseline);
                eta = $"  ·  ≈ {TimeSpan.FromSeconds(Math.Ceiling(Math.Clamp(seconds, 1, 86399))):hh\\:mm\\:ss} restantes";
            }
            return $"{percent:F0}%  ·  {speed:N2} MB/s{eta}";
        }
    }

    private void FinishTransfers()
    {
        if (_downloadService is DownloadService service) service.Transfers.Resume();
        _queueService.SetPaused(false);
        IsPaused = false;
        var notify = !IsCancelling && !_isShuttingDown && Options.Notify;
        IsDownloadingAll = false;
        IsCancelling = false;
        _queueOperationFinished?.TrySetResult();
        _queueOperationFinished = null;
        if (notify)
        {
            var completed = _completedNow;
            if (completed == 0 && !DownloadQueue.Any(i => i.IsError)) return;
            Finished?.Invoke($"{completed} concluído(s) nesta execução. {DownloadQueue.Count(i => i.IsError)} erro(s) na fila.");
        }
    }

    private void StartTransfers()
    {
        foreach (var entry in DownloadQueue) entry.SkipRun = false;
        _started = Environment.TickCount64;
        _completedNow = 0;
        _interrupted = false;
        NotificationFile = null;
        _completedAtStart = DownloadQueue.Count(i => i.IsDownloadComplete);
        if (Options.Remember && _lastEdited is { } item && DownloadQueue.Contains(item))
        {
            var preferences = item.CaptureQueuePreferences();
            Options.Format = preferences.Format;
            Options.Bitrate = preferences.AudioBitrate;
            SetOptions(Options, false);
        }
        IsCancelling = false;
        IsDownloadingAll = true;
        _queueOperationFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        NotifyProgress();
    }

    private void NotifyProgress()
    {
        OnPropertyChanged(nameof(TotalProgress));
        OnPropertyChanged(nameof(TransferSummary));
    }

    private bool HasRoom(int count)
    {
        if (DownloadQueue.Count(i => !i.IsDownloadComplete) + count <= DownloadQueuePersistenceService.MaximumItems)
            return true;
        InputError = $"O limite é de {DownloadQueuePersistenceService.MaximumItems} itens pendentes. Remova itens ou adicione um lote menor.";
        return false;
    }

    public bool IsQueuePersistenceEnabled { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddUrl))]
    [NotifyPropertyChangedFor(nameof(IsNotDownloading))]
    [NotifyPropertyChangedFor(nameof(IsLoadingPlaylistVisibility))]
    [NotifyCanExecuteChangedFor(nameof(AddUrlCommand))]
    [NotifyPropertyChangedFor(nameof(CanAcceptLinks))]
    public partial bool IsLoadingPlaylist { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotDownloading))]
    [NotifyPropertyChangedFor(nameof(IsDownloadingVisibility))]
    [NotifyPropertyChangedFor(nameof(IsNotDownloadingVisibility))]
    [NotifyPropertyChangedFor(nameof(CanAddUrl))]
    [NotifyPropertyChangedFor(nameof(CanStartDownloads))]
    [NotifyPropertyChangedFor(nameof(CanClearQueue))]
    [NotifyPropertyChangedFor(nameof(CanChangeFolder))]
    [NotifyPropertyChangedFor(nameof(CanCancelDownloads))]
    [NotifyPropertyChangedFor(nameof(DownloadButtonText))]
    [NotifyPropertyChangedFor(nameof(QueueSummary))]
    [NotifyCanExecuteChangedFor(nameof(AddUrlCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearQueueCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangeFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    public partial bool IsDownloadingAll { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancelDownloads))]
    [NotifyPropertyChangedFor(nameof(QueueSummary))]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    [NotifyPropertyChangedFor(nameof(CanAcceptLinks))]
    [NotifyPropertyChangedFor(nameof(CanAddUrl))]
    [NotifyCanExecuteChangedFor(nameof(AddUrlCommand))]
    public partial bool IsCancelling { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputErrorVisibility))]
    public partial string InputError { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineStatusVisibility))]
    public partial string EngineStatusMessage { get; set; } = string.Empty;

    public bool CanAcceptLinks => !_isShuttingDown && !IsCancelling && !IsLoadingPlaylist;
    public bool CanAddUrl => CanAcceptLinks && !string.IsNullOrWhiteSpace(Url);
    public bool CanStartDownloads => !_isShuttingDown && !IsDownloadingAll &&
        DownloadQueue.Any(item => item.HasMetadata && !item.IsDownloadComplete && !item.IsDownloading && !item.IsHeld) &&
        !DownloadQueue.Any(item => item.IsDownloading);
    public bool CanClearQueue => !_isShuttingDown && !IsDownloadingAll && DownloadQueue.Count > 0;
    public bool CanChangeFolder => !_isShuttingDown && !IsDownloadingAll;
    public bool CanCancelDownloads => IsDownloadingAll && !IsCancelling;
    public bool IsNotDownloading => !IsDownloadingAll && !IsLoadingPlaylist;
    public Visibility IsDownloadingVisibility => IsDownloadingAll ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IsNotDownloadingVisibility => IsDownloadingAll ? Visibility.Collapsed : Visibility.Visible;
    public Visibility HasItemsVisibility => DownloadQueue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IsQueueEmptyVisibility => DownloadQueue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility InputErrorVisibility => string.IsNullOrWhiteSpace(InputError) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EngineStatusVisibility => string.IsNullOrWhiteSpace(EngineStatusMessage) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility IsLoadingPlaylistVisibility => IsLoadingPlaylist ? Visibility.Visible : Visibility.Collapsed;
    public string DownloadButtonText => IsDownloadingAll ? "Baixando…" : DownloadQueue.Count > 1 ? "Baixar fila" : "Baixar";

    public string QueueSummary
    {
        get
        {
            var count = DownloadQueue.Count;
            if (count == 0) return "Nenhum item na fila";
            if (IsCancelling) return "Cancelando downloads…";
            var completed = DownloadQueue.Count(item => item.IsDownloadComplete);
            if (IsPaused) return $"{completed} de {count} concluídos · fila pausada";
            if (IsDownloadingAll) return $"{completed} de {count} concluídos · download em andamento";
            var held = DownloadQueue.Count(i => i.IsHeld);
            if (held > 0) return $"{completed} de {count} concluídos · {held} em pausa";
            var fetching = DownloadQueue.Count(item => item.IsFetching);
            if (fetching > 0) return $"{count} na fila · {fetching} em análise";
            if (completed == count) return count == 1 ? "Download concluído" : $"{count} downloads concluídos";
            var errors = DownloadQueue.Count(item => item.IsError);
            return errors > 0 ? $"{count} na fila · {errors} com erro" : count == 1 ? "1 item pronto para baixar" : $"{count} itens na fila";
        }
    }

    [ObservableProperty]
    public partial string DownloadFolder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsAutoPasteEnabled { get; set; }

    public MainPageViewModel() : this(new DownloadService())
    {
    }

    public MainPageViewModel(IDownloadService downloadService) : this(downloadService, SettingsService.LoadSettings())
    {
    }

    internal MainPageViewModel(IDownloadService downloadService, AppSettings settings)
    {
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _playlistPreviewService = downloadService as IPlaylistPreviewService;
        _queueService = new DownloadQueueService();
        _queuePersistenceService = new DownloadQueuePersistenceService();
        _dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        DownloadQueue.CollectionChanged += DownloadQueue_CollectionChanged;
        SetOptions(settings.Downloads, false, false);
        IsQueuePersistenceEnabled = settings.RestoreQueueOnStartup;
        SettingsService.QueuePersistenceSettingChanged += QueuePersistenceSettingChanged;
        DownloadFolder = string.IsNullOrEmpty(settings.LastDownloadFolder)
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : settings.LastDownloadFolder;
        IsAutoPasteEnabled = settings.IsAutoPasteEnabled;
        InputError = SettingsService.LastLoadWarning ?? string.Empty;
        _isInitializing = false;
    }

    private async Task CheckEngineHealthAsync(IDownloadEngineHealthProvider engineHealthProvider)
    {
        try
        {
            // Path resolution and Process.Start can block before the first await.
            var token = _healthLifetime.Token;
            var problem = await Task.Run(() => engineHealthProvider.GetEngineProblemAsync(token), token);
            if (!_isShuttingDown) EngineStatusMessage = problem ?? string.Empty;
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
        }
        catch (Exception exception)
        {
            if (_isShuttingDown) return;
            AppLogger.LogException(exception, "Could not check the download engine");
            EngineStatusMessage = "Não foi possível verificar as ferramentas. Use Configurar automaticamente ou confira yt-dlp.exe em Engine\\Bin e as pastas em Configurações.";
        }
    }

    public Task RefreshEngineHealthAsync()
    {
        if (_isShuttingDown || _downloadService is not IDownloadEngineHealthProvider provider)
            return Task.CompletedTask;
        if (_healthCheck.IsCompleted)
            _healthCheck = CheckEngineHealthAsync(provider);
        return _healthCheck;
    }

    public void ActivateClipboardMonitoring()
    {
        if (_isShuttingDown) return;
        IsClipboardMonitoringActive = true;
        UpdateClipboardSubscription();
        if (IsAutoPasteEnabled) _ = ReadClipboardIfAppropriateAsync();
    }

    public void DeactivateClipboardMonitoring()
    {
        IsClipboardMonitoringActive = false;
        UpdateClipboardSubscription();
    }

    private void UpdateClipboardSubscription()
    {
        var shouldSubscribe = IsClipboardMonitoringActive && IsAutoPasteEnabled && !_isShuttingDown;
        if (shouldSubscribe == _isClipboardSubscribed) return;
        if (shouldSubscribe) Clipboard.ContentChanged += Clipboard_ContentChanged;
        else Clipboard.ContentChanged -= Clipboard_ContentChanged;
        _isClipboardSubscribed = shouldSubscribe;
    }

    private void Clipboard_ContentChanged(object? sender, object e) =>
        _dispatcherQueue.TryEnqueue(() => _ = ReadClipboardIfAppropriateAsync());

    private async Task ReadClipboardIfAppropriateAsync()
    {
        if (_isReadingClipboard || !_isClipboardSubscribed || !CanAcceptLinks || !string.IsNullOrWhiteSpace(Url)) return;
        _isReadingClipboard = true;
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            var copiedText = await content.GetTextAsync();
            if (!_isClipboardSubscribed || !CanAcceptLinks || !string.IsNullOrWhiteSpace(Url) ||
                !MediaUrlPolicy.TryNormalizeHttpUrl(copiedText, out var normalized) ||
                normalized == _lastClipboardText || !MediaUrlPolicy.IsYouTubeVideoUrl(normalized)) return;
            _lastClipboardText = normalized;
            Url = normalized;
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex, "Clipboard access failed while auto-pasting a link");
        }
        finally { _isReadingClipboard = false; }
    }

    partial void OnIsAutoPasteEnabledChanged(bool value)
    {
        if (!_isInitializing)
        {
            try
            {
                SettingsService.UpdateSettings(settings => settings.IsAutoPasteEnabled = value);
            }
            catch (JsonFilePersistenceException)
            {
                InputError = "Não foi possível salvar as configurações. O arquivo anterior foi preservado; verifique as permissões e o espaço disponível.";
            }
        }
        UpdateClipboardSubscription();
        if (value && IsClipboardMonitoringActive) _ = ReadClipboardIfAppropriateAsync();
    }

    partial void OnUrlChanged(string value) => InputError = string.Empty;

    [RelayCommand(CanExecute = nameof(CanAddUrl))]
    private async Task AddUrl()
    {
        if (!CanAddUrl) return;
        if (!MediaUrlPolicy.TryNormalizeHttpUrl(Url, out var link))
        {
            InputError = "Digite um endereço válido começando com https:// ou http://.";
            return;
        }
        if (DownloadQueue.Any(item => MediaUrlPolicy.QueueKey(item.Url) == MediaUrlPolicy.QueueKey(link)))
        {
            InputError = "Este link já foi adicionado à fila.";
            return;
        }

        if (PlaylistUrlPolicy.MayRepresentPlaylist(link) && await TryHandlePlaylistAsync(link, explicitRequest: false))
            return;

        AddSingleQueueItem(link);
    }

    public async Task AddPlaylistFromUrlAsync()
    {
        if (!CanAcceptLinks)
            return;
        if (!MediaUrlPolicy.TryNormalizeHttpUrl(Url, out var link))
        {
            InputError = "Digite um endereço válido começando com https:// ou http://.";
            return;
        }

        await TryHandlePlaylistAsync(link, explicitRequest: true);
    }

    [RelayCommand]
    private void CancelPlaylistPreview() => _playlistPreviewCts?.Cancel();

    private void AddSingleQueueItem(string link)
    {
        if (_isShuttingDown || IsCancelling)
            return;
        if (!HasRoom(1)) return;
        Url = string.Empty;
        var item = CreateQueueItem(link);
        _ = FetchMetadataAndRefreshEngineAsync(item);
    }

    private async Task<bool> TryHandlePlaylistAsync(string link, bool explicitRequest)
    {
        if (_playlistPreviewService is null)
        {
            InputError = explicitRequest
                ? "A engine atual não oferece suporte à prévia de playlists."
                : "Não foi possível verificar se este endereço é uma playlist. Use a ação Playlist para tentar novamente.";
            return true;
        }

        IsLoadingPlaylist = true;
        InputError = string.Empty;
        using var operation = new CancellationTokenSource();
        _playlistPreviewCts = operation;
        _playlistPreviewFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selectionWasRequested = false;
        try
        {
            var preview = await _playlistPreviewService.FetchPlaylistPreviewAsync(link, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            CompletePlaylistProcess(operation);
            if (preview is null)
            {
                if (PlaylistUrlPolicy.IsAmbiguousVideoAndPlaylistUrl(link) &&
                    PlaylistSelectionRequested is { } selectionRequested)
                {
                    selectionWasRequested = true;
                    var decision = await selectionRequested(
                        new PlaylistPreview(null, null, null, null, Array.Empty<PlaylistVideoEntry>(), false),
                        true);
                    operation.Token.ThrowIfCancellationRequested();
                    if (_isShuttingDown)
                        return true;
                    if (decision.Choice == PlaylistInputChoice.AddVideoOnly)
                        AddSingleQueueItem(link);
                    else if (decision.Choice == PlaylistInputChoice.SelectPlaylistVideos)
                        InputError = "O yt-dlp não retornou vídeos disponíveis para esta playlist.";
                    return true;
                }

                InputError = "O yt-dlp não identificou uma playlist compatível neste endereço.";
                return true;
            }

            var ambiguous = PlaylistUrlPolicy.IsAmbiguousVideoAndPlaylistUrl(link);
            PlaylistInputSelection selection;
            if (PlaylistSelectionRequested is null)
                selection = new PlaylistInputSelection(PlaylistInputChoice.Cancel, Array.Empty<int>());
            else
            {
                selectionWasRequested = true;
                selection = await PlaylistSelectionRequested(preview, ambiguous);
            }
            operation.Token.ThrowIfCancellationRequested();
            if (_isShuttingDown)
                return true;

            if (selection.Choice == PlaylistInputChoice.AddVideoOnly)
            {
                AddSingleQueueItem(link);
                return true;
            }
            if (selection.Choice != PlaylistInputChoice.SelectPlaylistVideos)
                return true;

            var resolved = PlaylistPreviewPolicy.ResolveSelection(
                preview,
                selection.SelectedPositions,
                DownloadQueue.Select(item => item.Url));
            if (resolved.Urls.Count == 0)
            {
                InputError = resolved.DuplicateCount > 0
                    ? "Os vídeos selecionados já estão na fila ou não têm um endereço individual disponível."
                    : "Selecione ao menos um vídeo disponível com endereço individual.";
                return true;
            }

            if (!HasRoom(resolved.Urls.Count)) return true;
            var addedItems = resolved.Urls.Select(CreateQueueItem).ToList();
            foreach (var added in addedItems) added.Playlist = preview.Title ?? "Playlist";
            Url = string.Empty;
            InputError = resolved.DuplicateCount > 0 || resolved.UnavailableCount > 0
                ? $"{resolved.DuplicateCount} duplicados e {resolved.UnavailableCount} indisponíveis foram ignorados."
                : string.Empty;
            _ = FetchBatchMetadataAndRefreshEngineAsync(addedItems);
            return true;
        }
        catch (OperationCanceledException)
        {
            CompletePlaylistProcess(operation);
            if (!_isShuttingDown)
                InputError = "Leitura da playlist cancelada.";
            return true;
        }
        catch (Exception exception)
        {
            CompletePlaylistProcess(operation);
            AppLogger.LogException(exception, "Could not load playlist preview");
            if (!selectionWasRequested &&
                PlaylistUrlPolicy.IsAmbiguousVideoAndPlaylistUrl(link) &&
                PlaylistSelectionRequested is { } selectionRequested)
            {
                try
                {
                    var decision = await selectionRequested(
                        new PlaylistPreview(null, null, null, null, Array.Empty<PlaylistVideoEntry>(), false),
                        true);
                    if (decision.Choice == PlaylistInputChoice.AddVideoOnly)
                    {
                        AddSingleQueueItem(link);
                        return true;
                    }
                    if (decision.Choice == PlaylistInputChoice.SelectPlaylistVideos)
                        InputError = "Não foi possível carregar os vídeos da playlist. Tente novamente ou escolha somente o vídeo.";
                    return true;
                }
                catch (Exception dialogException)
                {
                    AppLogger.LogException(dialogException, "Could not show the ambiguous video/playlist choice");
                }
            }

            InputError = exception.Message.Length > 240
                ? exception.Message[..237] + "..."
                : $"Não foi possível carregar a playlist: {exception.Message}";
            return true;
        }
        finally
        {
            CompletePlaylistProcess(operation);
            IsLoadingPlaylist = false;
        }
    }

    private void CompletePlaylistProcess(CancellationTokenSource operation)
    {
        if (ReferenceEquals(_playlistPreviewCts, operation))
            _playlistPreviewCts = null;
        _playlistPreviewFinished?.TrySetResult();
        _playlistPreviewFinished = null;
    }

    public BatchUrlPreview PreviewBatchUrls(string? input) =>
        BatchUrlPolicy.CreatePreview(input, DownloadQueue.Select(item => item.Url));

    public int AddBatchUrls(string? input)
    {
        if (!CanAcceptLinks)
            return 0;

        var preview = PreviewBatchUrls(input);
        if (preview.IsOverLimit)
        {
            InputError = $"O lote contém {preview.NonEmptyLineCount} links. O limite é {BatchUrlPolicy.MaximumLinks}; divida-o em lotes menores.";
            return 0;
        }

        var readyUrls = new List<string>();
        foreach (var entry in preview.Entries)
        {
            if (entry.Status == BatchUrlStatus.Ready && entry.NormalizedUrl is { } normalizedUrl)
                readyUrls.Add(normalizedUrl);
        }

        if (readyUrls.Count == 0)
        {
            InputError = "Nenhum link válido e novo para adicionar. Confira a prévia e tente novamente.";
            return 0;
        }

        if (!HasRoom(readyUrls.Count)) return 0;
        var addedItems = new List<DownloadItemViewModel>(readyUrls.Count);
        foreach (var url in readyUrls)
            addedItems.Add(CreateQueueItem(url));

        InputError = string.Empty;
        _ = FetchBatchMetadataAndRefreshEngineAsync(addedItems);
        return addedItems.Count;
    }

    private DownloadItemViewModel CreateQueueItem(string link)
    {
        var item = new DownloadItemViewModel(link, _downloadService);
        item.ApplyDefaults(Options);
        item.Compact = Compact;
        item.OnRemoveRequested = item => RemoveItems(new[] { item });
        item.OnRetryDownloadRequested = RetryDownloadAsync;
        DownloadQueue.Add(item);
        return item;
    }

    private async Task RetryDownloadAsync(DownloadItemViewModel item, bool saveAsNewCopy)
    {
        await RunItemAsync(item, saveAsNewCopy);
    }

    private readonly Stack<(DownloadItemViewModel Item, int Index)[]> _undo = new();
    [ObservableProperty]
    public partial bool Compact { get; set; }
    partial void OnCompactChanged(bool value)
    {
        foreach (var item in DownloadQueue) item.Compact = value;
    }
    public bool CanUndo => _undo.Count > 0;
    public string SizeSummary
    {
        get
        {
            var pending = DownloadQueue.Where(item => !item.IsDownloadComplete).ToArray();
            var total = pending.Sum(item => item.EstimatedBytes);
            if (total <= 0) return "";
            var label = total >= 1e9 ? $"{total / 1e9:N2} GB" : $"{total / 1e6:N1} MB";
            return (pending.Any(i => i.EstimatedBytes == 0) ? "≥ " : "≈ ") + label;
        }
    }

    public void RemoveItems(IEnumerable<DownloadItemViewModel> items)
    {
        var removed = items.Where(i => i.CanEditQueue && DownloadQueue.Contains(i))
            .Select(i => (Item: i, Index: DownloadQueue.IndexOf(i))).OrderBy(i => i.Index).ToArray();
        if (removed.Length == 0) return;
        if (IsDownloadingAll && removed.Any(i => !i.Item.IsDownloadComplete)) _interrupted = true;
        if (_undo.Sum(group => group.Length) + removed.Length > 500 || _undo.Count >= 20) _undo.Clear();
        _undo.Push(removed);
        foreach (var entry in removed.Reverse())
        {
            entry.Item.CancelCurrentOperation();
            DownloadQueue.Remove(entry.Item);
        }
        OnPropertyChanged(nameof(CanUndo));
    }

    public void Undo()
    {
        if (!CanAcceptLinks || !_undo.TryPeek(out var batch) || !HasRoom(batch.Length)) return;
        _undo.Pop();
        foreach (var (item, index) in batch)
        {
            if (DownloadQueue.Any(i => MediaUrlPolicy.QueueKey(i.Url) == MediaUrlPolicy.QueueKey(item.Url))) continue;
            item.Compact = Compact;
            DownloadQueue.Insert(Math.Min(DownloadQueue.Count, index), item);
            if (!item.HasMetadata) _ = ReloadAsync(item);
        }
        OnPropertyChanged(nameof(CanUndo));
        async Task ReloadAsync(DownloadItemViewModel item)
        {
            while (item.IsFetching && !_isShuttingDown) await Task.Delay(50);
            if (!_isShuttingDown && DownloadQueue.Contains(item)) await item.FetchMetadataAsync();
        }
    }

    public async Task RunItemAsync(DownloadItemViewModel item, bool copy = false)
    {
        if (!DownloadQueue.Contains(item) || IsCancelling || _isShuttingDown || item.IsDownloadComplete || item.IsDownloading) return;
        if (item.IsHeld) item.Hold(false);
        item.SkipRun = false;
        if (!item.HasMetadata && !item.IsFetching) await item.FetchMetadataAsync();
        if (item.IsDownloading || !item.HasMetadata || !DownloadQueue.Contains(item) || _isShuttingDown) return;
        if (IsDownloadingAll)
        {
            DownloadQueue.Move(DownloadQueue.IndexOf(item), 0);
            _queueService.Request(item, copy);
            item.StatusMessage = "Prioridade na próxima vaga.";
            return;
        }
        await RunAsync(new[] { item }, copy ? item : null);
    }

    public async Task RetryErrorsAsync()
    {
        if (IsDownloadingAll || _isShuttingDown) return;
        var errors = DownloadQueue.Where(i => i.IsError && !i.HasFileConflict).ToList();
        if (errors.Count == 0) { InputError = "Sem falhas para repetir. Resolva conflitos de arquivo no cartão."; return; }
        await Task.WhenAll(errors.Where(i => i.CanRetryAnalysis).Select(i => i.FetchMetadataAsync()));
        errors.RemoveAll(i => !i.HasMetadata || !DownloadQueue.Contains(i));
        if (errors.Count > 0 && !IsDownloadingAll && !_isShuttingDown) await RunAsync(errors);
    }

    public bool CompletedCleanly { get; private set; }
    public event Action<bool>? RunEnded;

    private async Task RunAsync(IReadOnlyCollection<DownloadItemViewModel>? only = null, DownloadItemViewModel? copy = null)
    {
        if (IsDownloadingAll || _isShuttingDown) return;
        StartTransfers();
        CompletedCleanly = false;
        try
        {
            var estimate = (only ?? DownloadQueue).Where(i => !i.IsDownloadComplete && !i.IsHeld).Sum(i => i.EstimatedBytes);
            var folder = DownloadFolder;
            await Task.Run(() => MediaTools.CheckSpace(folder, estimate));
            if (_isShuttingDown || IsCancelling) return;
            await _queueService.DownloadAllAsync(DownloadQueue, folder, Options.Parallelism, only, copy);
            CompletedCleanly = !IsCancelling && !_interrupted && _completedNow > 0 && DownloadQueue.Count > 0 && DownloadQueue.All(i => i.IsDownloadComplete);
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex, "Queue operation failed");
            InputError = ex is IOException ? ex.Message : "Não foi possível concluir a fila. Confira a pasta de destino.";
        }
        finally
        {
            FinishTransfers();
            if (!_isShuttingDown) RunEnded?.Invoke(CompletedCleanly);
        }
    }

    private async Task FetchMetadataAndRefreshEngineAsync(DownloadItemViewModel item)
    {
        await item.FetchMetadataAsync();
        await CheckHistoryAsync(new[] { item });
        await RefreshEngineHealthAsync();
    }

    private async Task FetchBatchMetadataAndRefreshEngineAsync(IReadOnlyCollection<DownloadItemViewModel> items)
    {
        await Task.WhenAll(items.Select(item => item.FetchMetadataAsync()));
        await CheckHistoryAsync(items);
        await RefreshEngineHealthAsync();
    }

    private async Task CheckHistoryAsync(IEnumerable<DownloadItemViewModel> items)
    {
        if (!Options.CheckHistory || _downloadService is not DownloadService) return;
        var history = await HistoryService.LoadHistoryAsync();
        var keys = await Task.Run(() => history.Where(i => i.IsFileAvailable).Select(i => MediaUrlPolicy.QueueKey(i.Url)).ToHashSet());
        foreach (var item in items)
            if (keys.Contains(MediaUrlPolicy.QueueKey(item.Url))) item.PresetNotice = "Já baixado. Confira o Histórico antes de repetir.";
    }

    private void DownloadQueue_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var current = DownloadQueue.ToHashSet();
        foreach (var removed in _observedItems.Where(item => !current.Contains(item)).ToList())
        {
            removed.PropertyChanged -= Item_PropertyChanged;
            _observedItems.Remove(removed);
        }
        foreach (var added in DownloadQueue.Where(item => !_observedItems.Contains(item)))
        {
            added.PropertyChanged += Item_PropertyChanged;
            _observedItems.Add(added);
        }
        NotifyQueueStateChanged();
        ScheduleQueueSave();
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsDownloadingAll && e.PropertyName == nameof(DownloadItemViewModel.SkipRun)
            && sender is DownloadItemViewModel { SkipRun: true }) _interrupted = true;
        if (IsDownloadingAll && e.PropertyName == nameof(DownloadItemViewModel.IsDownloadComplete)
            && sender is DownloadItemViewModel { IsDownloadComplete: true } finished)
        {
            _completedNow++;
            NotificationFile = finished.DownloadedFilePath;
        }
        if (IsDownloadingAll && e.PropertyName is nameof(DownloadItemViewModel.Progress) or nameof(DownloadItemViewModel.Speed)
            or nameof(DownloadItemViewModel.IsDownloading) or nameof(DownloadItemViewModel.IsDownloadComplete))
        {
            if (!_pendingProgress)
                _pendingProgress = _dispatcherQueue.TryEnqueue(() => { _pendingProgress = false; NotifyProgress(); });
        }
        if (e.PropertyName is nameof(DownloadItemViewModel.IsFetching) or nameof(DownloadItemViewModel.HasMetadata)
            or nameof(DownloadItemViewModel.IsDownloadComplete) or nameof(DownloadItemViewModel.IsDownloading)
            or nameof(DownloadItemViewModel.IsError) or nameof(DownloadItemViewModel.IsHeld)) NotifyQueueStateChanged();
        if (e.PropertyName == nameof(DownloadItemViewModel.MediaInfo)) OnPropertyChanged(nameof(SizeSummary));

        if (e.PropertyName == nameof(DownloadItemViewModel.IsDownloadComplete))
            SaveQueueImmediately();
        else if (e.PropertyName is nameof(DownloadItemViewModel.OutputFormat)
            or nameof(DownloadItemViewModel.CustomName)
            or nameof(DownloadItemViewModel.SelectedFormat)
            or nameof(DownloadItemViewModel.SelectedAudioBitrate))
        {
            if (!_applying && sender is DownloadItemViewModel { IsFetching: false, HasMetadata: true, CanEditQueue: true } item)
            {
                _lastEdited = item;
                if (Options.Remember && e.PropertyName == nameof(DownloadItemViewModel.SelectedFormat) &&
                    item.SelectedFormat?.Height is int height && DownloadOptions.Heights.Contains(height))
                    Options.Height = height;
            }
            ScheduleQueueSave();
        }
    }

    private void NotifyQueueStateChanged()
    {
        if (IsDownloadingAll) _queueService.Refresh();
        OnPropertyChanged(nameof(SizeSummary));
        OnPropertyChanged(nameof(HasItemsVisibility));
        OnPropertyChanged(nameof(DownloadButtonText));
        OnPropertyChanged(nameof(IsQueueEmptyVisibility));
        OnPropertyChanged(nameof(CanStartDownloads));
        OnPropertyChanged(nameof(CanClearQueue));
        OnPropertyChanged(nameof(QueueSummary));
        DownloadAllCommand.NotifyCanExecuteChanged();
        ClearQueueCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanClearQueue))]
    private void ClearQueue()
    {
        if (CanClearQueue) { _lastEdited = null; RemoveItems(DownloadQueue); }
    }

    [RelayCommand(CanExecute = nameof(CanChangeFolder))]
    private async Task ChangeFolderAsync()
    {
        if (!CanChangeFolder) return;
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads;
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder != null && CanChangeFolder)
        {
            DownloadFolder = folder.Path;
            try
            {
                SettingsService.UpdateSettings(settings => settings.LastDownloadFolder = DownloadFolder);
            }
            catch (JsonFilePersistenceException)
            {
                InputError = "A pasta foi alterada nesta sessão, mas não foi possível salvar a preferência. O arquivo anterior foi preservado.";
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartDownloads))]
    private async Task DownloadAllAsync()
    {
        if (!CanStartDownloads) return;
        await RunAsync();
    }

    [RelayCommand(CanExecute = nameof(CanCancelDownloads))]
    private void CancelAll()
    {
        if (!CanCancelDownloads) return;
        IsCancelling = true;
        _queueService.CancelAll(DownloadQueue);
    }

    public async Task ShutdownAsync()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        _healthLifetime.Cancel();
        _healthLifetime.Dispose();
        DeactivateClipboardMonitoring();
        _queueService.CancelAll(DownloadQueue);
        _playlistPreviewCts?.Cancel();
        if (_playlistPreviewFinished is { } playlistPreviewFinished)
            await playlistPreviewFinished.Task;
        if (_queueOperationFinished is { } queueOperationFinished)
            await queueOperationFinished.Task;
        SettingsService.QueuePersistenceSettingChanged -= QueuePersistenceSettingChanged;
        _queueSaveDebounce?.Cancel();
        _queueSaveDebounce?.Dispose();
        _queueSaveDebounce = null;
        try
        {
            await _queueSaveTask;
            if (IsQueuePersistenceEnabled && _queuePersistenceReady)
                await SaveQueueSnapshotAsync();
        }
        catch (JsonFilePersistenceException exception)
        {
            AppLogger.LogException(exception, "Failed to persist the download queue during shutdown");
        }
        foreach (var item in _observedItems) item.PropertyChanged -= Item_PropertyChanged;
        _observedItems.Clear();
        DownloadQueue.CollectionChanged -= DownloadQueue_CollectionChanged;
    }

    public async Task<DownloadQueueLoadResult?> LoadSavedQueueAsync()
    {
        if (!IsQueuePersistenceEnabled || _queueRestoreInitialized)
            return null;

        _queueRestoreInitialized = true;
        var result = await _queuePersistenceService.LoadAsync();
        if (result.Snapshot.Items.Count > 0)
            return result;

        _queuePersistenceReady = true;
        ScheduleQueueSave();
        return null;
    }

    public void RestoreSavedQueue(DownloadQueueSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_isShuttingDown || !IsQueuePersistenceEnabled)
            return;

        var restoredItems = new List<(DownloadItemViewModel Item, PersistedQueueItem Preferences)>();
        foreach (var preferences in snapshot.Items)
        {
            if (DownloadQueue.Any(item => MediaUrlPolicy.QueueKey(item.Url) == MediaUrlPolicy.QueueKey(preferences.Url)))
                continue;

            var item = CreateQueueItem(preferences.Url);
            item.RestoreQueuePreferences(preferences);
            restoredItems.Add((item, preferences));
        }

        _queueRestoreInitialized = true;
        _queuePersistenceReady = true;
        _ = FetchRestoredMetadataAsync(restoredItems);
    }

    public async Task DiscardSavedQueueAsync()
    {
        await _queuePersistenceService.DiscardAsync();
        _queueRestoreInitialized = true;
        _queuePersistenceReady = true;
        ScheduleQueueSave();
    }

    public void DeferSavedQueueRestoration()
    {
        _queueRestoreInitialized = true;
        _queuePersistenceReady = false;
        InputError = "A fila salva foi mantida. Restaure ou descarte-a para salvar alterações da fila atual.";
    }

    private async Task FetchRestoredMetadataAsync(
        IReadOnlyCollection<(DownloadItemViewModel Item, PersistedQueueItem Preferences)> items)
    {
        await Task.WhenAll(items.Select(async entry =>
        {
            await entry.Item.FetchMetadataAsync();
            if (entry.Item.IsError)
                entry.Item.StatusMessage = "Não foi possível atualizar os dados deste link. Tente analisar novamente.";
        }));
        await RefreshEngineHealthAsync();
        ScheduleQueueSave();
    }

    private void QueuePersistenceSettingChanged(bool enabled)
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            ApplyQueuePersistenceSetting(enabled);
            return;
        }

        _dispatcherQueue.TryEnqueue(() => ApplyQueuePersistenceSetting(enabled));
    }

    private void ApplyQueuePersistenceSetting(bool enabled)
    {
        if (_isShuttingDown || IsQueuePersistenceEnabled == enabled)
            return;

        IsQueuePersistenceEnabled = enabled;
        _queueRestoreInitialized = false;
        _queuePersistenceReady = false;
        if (enabled)
        {
            if (DownloadQueue.Count != 0) { _queuePersistenceReady = true; ScheduleQueueSave(); }
            return;
        }

        _queueSaveDebounce?.Cancel();
        _queueSaveDebounce?.Dispose();
        _queueSaveDebounce = null;
    }

    private void ScheduleQueueSave()
    {
        if (!IsQueuePersistenceEnabled || !_queuePersistenceReady || _isShuttingDown)
            return;

        _queueSaveDebounce?.Cancel();
        _queueSaveDebounce?.Dispose();
        _queueSaveDebounce = new CancellationTokenSource();
        _queueSaveTask = SaveQueueAfterDelayAsync(_queueSaveDebounce.Token);
    }

    private void SaveQueueImmediately()
    {
        if (!IsQueuePersistenceEnabled || !_queuePersistenceReady || _isShuttingDown)
            return;

        _queueSaveDebounce?.Cancel();
        _queueSaveDebounce?.Dispose();
        _queueSaveDebounce = null;
        _queueSaveTask = SaveQueueImmediatelyAsync();
    }

    private async Task SaveQueueImmediatelyAsync()
    {
        try
        {
            await SaveQueueSnapshotAsync();
        }
        catch (JsonFilePersistenceException exception)
        {
            AppLogger.LogException(exception, "Failed to persist a completed download state");
            InputError = "Não foi possível atualizar a fila salva. A cópia anterior foi preservada; verifique permissões e espaço disponível.";
        }
    }

    private async Task SaveQueueAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(350), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await SaveQueueSnapshotAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (JsonFilePersistenceException exception)
        {
            AppLogger.LogException(exception, "Failed to persist the download queue");
            InputError = "Não foi possível salvar a fila. A cópia anterior foi preservada; verifique permissões e espaço disponível.";
        }
    }

    private Task SaveQueueSnapshotAsync()
    {
        var snapshot = new DownloadQueueSnapshot
        {
            Items = DownloadQueue
                .Where(item => !item.IsDownloadComplete)
                .Select(item => item.CaptureQueuePreferences())
                .ToList()
        };
        return _queuePersistenceService.SaveAsync(snapshot);
    }
}
