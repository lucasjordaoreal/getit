using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GetIt_App.Models;
using GetIt_App.Services;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace GetIt_App.ViewModels;

public partial class DownloadItemViewModel : ObservableObject
{
    private static readonly HttpClient ThumbnailHttpClient = CreateThumbnailHttpClient();
    private readonly IDownloadService _downloadService;
    private readonly SemaphoreSlim _downloadLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _thumbnailCts;
    private int _thumbnailRequestId;
    private DownloadPreset _requestedPreset = DownloadPreset.VideoMp4;
    private PersistedQueueItem? _restoredPreferences;

    public string Url { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(IsFetchingVisibility))]
    [NotifyPropertyChangedFor(nameof(CanRetryAnalysis))]
    [NotifyPropertyChangedFor(nameof(RetryAnalysisVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetryAnalysisCommand))]
    public partial bool IsFetching { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(IsNotDownloading))]
    [NotifyPropertyChangedFor(nameof(IsDownloadingVisibility))]
    [NotifyPropertyChangedFor(nameof(CanEditQueue))]
    [NotifyPropertyChangedFor(nameof(CanRetryDownload))]
    [NotifyPropertyChangedFor(nameof(CanRetryAnalysis))]
    [NotifyPropertyChangedFor(nameof(RetryAnalysisVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrepareAnotherDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAnotherCopyCommand))]
    public partial bool IsDownloading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditQueue))]
    [NotifyPropertyChangedFor(nameof(IsNotDownloading))]
    [NotifyPropertyChangedFor(nameof(CanRetryDownload))]
    [NotifyPropertyChangedFor(nameof(CanRetryAnalysis))]
    [NotifyPropertyChangedFor(nameof(RetryAnalysisVisibility))]
    [NotifyPropertyChangedFor(nameof(RetryDownloadVisibility))]
    [NotifyPropertyChangedFor(nameof(SaveAnotherCopyVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrepareAnotherDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryAnalysisCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAnotherCopyCommand))]
    public partial bool IsQueueLocked { get; set; }

    public bool IsNotBusy => !IsFetching && !IsDownloading;
    public bool IsNotDownloading => !IsDownloading && !IsQueueLocked;
    public bool CanEditQueue => !IsDownloading && !IsQueueLocked;

    public Microsoft.UI.Xaml.Visibility IsFetchingVisibility => IsFetching ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility IsDownloadingVisibility => IsDownloading ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMetadata))]
    [NotifyPropertyChangedFor(nameof(HasMetadataVisibility))]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    [NotifyPropertyChangedFor(nameof(CanRetryAnalysis))]
    [NotifyPropertyChangedFor(nameof(RetryAnalysisVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    [NotifyPropertyChangedFor(nameof(CanRetryDownload))]
    [NotifyPropertyChangedFor(nameof(RetryDownloadVisibility))]
    [NotifyPropertyChangedFor(nameof(SaveAnotherCopyVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetryDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAnotherCopyCommand))]
    public partial VideoMetadata? Metadata { get; set; }

    [ObservableProperty]
    public partial BitmapImage? ThumbnailImage { get; set; }

    public bool HasMetadata => Metadata != null;
    public string DisplayTitle => string.IsNullOrWhiteSpace(Metadata?.Title) ? Url : Metadata.Title;
    public Microsoft.UI.Xaml.Visibility HasMetadataVisibility => HasMetadata ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresetNoticeVisibility))]
    public partial string PresetNotice { get; set; } = string.Empty;

    public Microsoft.UI.Xaml.Visibility PresetNoticeVisibility =>
        string.IsNullOrWhiteSpace(PresetNotice) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    private DownloadOptions _defaults = new();

    public void ApplyDefaults(DownloadOptions options)
    {
        _defaults = options;
        ApplyPreset(options.Format switch
        {
            "MP3" or "WAV" => DownloadPreset.AudioMp3,
            "FLAC" => DownloadPreset.AudioFlac,
            _ => DownloadPreset.VideoMp4
        });
        if (Metadata is { } metadata)
        {
            SelectHeight();
            ApplyPresetCompatibility(metadata);
        }
        else ApplySavedFormat(options.Format);
    }

    private void SelectHeight()
    {
        var height = DownloadOptions.ChooseHeight(AvailableFormats.Select(f => f.Height ?? 0), _defaults.Height);
        SelectedFormat = AvailableFormats.FirstOrDefault(f => f.Height == height) ?? AvailableFormats.FirstOrDefault();
    }

    public string MediaInfo
    {
        get
        {
            if (Metadata is not { } media) return "";
            var details = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(media.DurationString)) details.Add(media.DurationString);
            double? size = null;
            if ((IsMp4Selected || IsMovSelected) && SelectedFormat is { } video)
            {
                details.Add(video.DisplayName);
                if (!string.IsNullOrWhiteSpace(video.VideoCodec)) details.Add(video.VideoCodec.Split('.')[0].ToUpperInvariant());
                size = video.Estimate(media.Duration);
                if (!video.HasAudio)
                    size += media.Formats.LastOrDefault(f => f.HasAudio && !f.HasVideo)?.Estimate(media.Duration);
            }
            else if (IsMp3Selected && int.TryParse(SelectedAudioBitrate?.Value, out var kbps))
                size = media.Duration * kbps * 125;
            else if (IsWavSelected) size = media.Duration * 44100 * 4;
            else if (IsFlacSelected) size = media.Duration * 44100 * 4 * 0.65;
            if (size is > 0)
                details.Add($"{(IsMovSelected ? "Fonte " : "")}≈ {size / 1000000:N1} MB");
            return string.Join("  ·  ", details);
        }
    }

    public void ApplyPreset(DownloadPreset preset)
    {
        _requestedPreset = preset;
        PresetNotice = string.Empty;
        var defaults = DownloadPresetPolicy.GetDefaults(preset);
        switch (defaults.Format)
        {
            case DownloadPresetFormat.Mp4:
                IsMp4Selected = true;
                break;
            case DownloadPresetFormat.Mp3:
                IsMp3Selected = true;
                break;
            case DownloadPresetFormat.Flac:
                IsFlacSelected = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(preset));
        }

        if (defaults.AudioBitrate is not null)
            SelectedAudioBitrate = AvailableAudioBitrates.FirstOrDefault(bitrate => bitrate.Value == defaults.AudioBitrate);
    }

    public PersistedQueueItem CaptureQueuePreferences() => new()
    {
        Url = Url,
        Format = IsMovSelected ? "MOV" :
            IsMp3Selected ? "MP3" :
            IsWavSelected ? "WAV" :
            IsFlacSelected ? "FLAC" : "MP4",
        VideoFormatId = SelectedFormat?.FormatId,
        AudioBitrate = SelectedAudioBitrate?.Value ?? "320"
    };

    public void RestoreQueuePreferences(PersistedQueueItem preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _restoredPreferences = preferences;
        _requestedPreset = DownloadPreset.Custom;
        ApplySavedFormat(preferences.Format);
        SelectedAudioBitrate = AvailableAudioBitrates.FirstOrDefault(bitrate => bitrate.Value == preferences.AudioBitrate)
            ?? AvailableAudioBitrates[0];
    }

    private void ApplySavedFormat(string format)
    {
        switch (format)
        {
            case "MOV":
                IsMovSelected = true;
                break;
            case "MP3":
                IsMp3Selected = true;
                break;
            case "WAV":
                IsWavSelected = true;
                break;
            case "FLAC":
                IsFlacSelected = true;
                break;
            default:
                IsMp4Selected = true;
                break;
        }
    }

    private void ApplyPresetCompatibility(VideoMetadata metadata)
    {
        var hasAudio = metadata.Formats.Any(format => format.HasAudio);
        var hasVideo = metadata.Formats.Any(format => format.HasVideo);
        var resolution = DownloadPresetPolicy.ResolveFormat(_requestedPreset, hasAudio, hasVideo);
        switch (resolution.Format)
        {
            case DownloadPresetFormat.Mp4:
                IsMp4Selected = true;
                break;
            case DownloadPresetFormat.Mp3:
                IsMp3Selected = true;
                SelectedAudioBitrate = AvailableAudioBitrates.FirstOrDefault(bitrate => bitrate.Value == "320")
                    ?? AvailableAudioBitrates.FirstOrDefault();
                break;
            case DownloadPresetFormat.Flac:
                IsFlacSelected = true;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(resolution));
        }

        if (resolution.Notice == null)
        {
            if (_defaults.Format is "MOV" or "WAV") ApplySavedFormat(_defaults.Format);
            if (IsMp3Selected) SelectedAudioBitrate = AvailableAudioBitrates.First(b => b.Value == _defaults.Bitrate);
        }
        PresetNotice = resolution.Notice ??
            (resolution.Format == DownloadPresetFormat.Mp4 && AvailableFormats.Count == 0
                ? "O link não informou resoluções de vídeo. Será usada a qualidade compatível recomendada pela engine."
                : string.Empty);
    }

    partial void OnMetadataChanged(VideoMetadata? value)
    {
        var requestId = Interlocked.Increment(ref _thumbnailRequestId);
        ThumbnailImage = null;
        _thumbnailCts?.Cancel();
        _thumbnailCts = null;

        if (!Uri.TryCreate(value?.Thumbnail, UriKind.Absolute, out var thumbnailUri) ||
            (thumbnailUri.Scheme != Uri.UriSchemeHttp && thumbnailUri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        var thumbnailCts = new CancellationTokenSource();
        _thumbnailCts = thumbnailCts;
        _ = LoadThumbnailAsync(value, thumbnailUri, requestId, thumbnailCts);
    }

    private static HttpClient CreateThumbnailHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) GetIt/1.0");
        return client;
    }

    private async Task LoadThumbnailAsync(VideoMetadata? metadata, Uri thumbnailUri, int requestId, CancellationTokenSource operation)
    {
        using (operation)
        {
            try
            {
                foreach (var candidate in GetThumbnailCandidates(metadata, thumbnailUri))
                {
                    try
                    {
                        var imageBytes = await ThumbnailHttpClient.GetByteArrayAsync(candidate, operation.Token);
                        using var stream = new InMemoryRandomAccessStream();
                        using (var writer = new DataWriter(stream))
                        {
                            writer.WriteBytes(imageBytes);
                            await writer.StoreAsync();
                            await writer.FlushAsync();
                            writer.DetachStream();
                        }
                        operation.Token.ThrowIfCancellationRequested();
                        stream.Seek(0);
                        var image = new BitmapImage { DecodePixelWidth = 256 };
                        await image.SetSourceAsync(stream);
                        if (requestId == Volatile.Read(ref _thumbnailRequestId) && !operation.IsCancellationRequested)
                            ThumbnailImage = image;
                        return;
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        AppLogger.LogWarning($"Failed to load thumbnail from {candidate}: {ex.Message}");
                    }
                }
                AppLogger.LogWarning($"No thumbnail could be loaded for video {metadata?.Id ?? "unknown"}.");
            }
            finally
            {
                if (ReferenceEquals(_thumbnailCts, operation)) _thumbnailCts = null;
            }
        }
    }

    private static IEnumerable<Uri> GetThumbnailCandidates(VideoMetadata? metadata, Uri thumbnailUri)
    {
        if (!thumbnailUri.Host.EndsWith("ytimg.com", StringComparison.OrdinalIgnoreCase))
        {
            yield return thumbnailUri;
            yield break;
        }

        var compatibleUri = new UriBuilder(thumbnailUri);
        compatibleUri.Path = compatibleUri.Path.Replace("/vi_webp/", "/vi/", StringComparison.OrdinalIgnoreCase);
        if (compatibleUri.Path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            compatibleUri.Path = compatibleUri.Path[..^5] + ".jpg";
        }

        yield return compatibleUri.Uri;

        if (!string.IsNullOrWhiteSpace(metadata?.Id))
        {
            yield return new Uri($"https://i.ytimg.com/vi/{Uri.EscapeDataString(metadata.Id)}/hqdefault.jpg");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoOptionsVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial bool IsMp4Selected { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoOptionsVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial bool IsMovSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMp3OptionsVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial bool IsMp3Selected { get; set; }

    public Microsoft.UI.Xaml.Visibility IsVideoOptionsVisibility => (IsMp4Selected || IsMovSelected) ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility IsMp3OptionsVisibility => IsMp3Selected ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    partial void OnIsMp4SelectedChanged(bool value)
    {
        if (value) { IsMp3Selected = false; IsMovSelected = false; IsWavSelected = false; IsFlacSelected = false; }
        else if (!IsMovSelected && !IsMp3Selected && !IsWavSelected && !IsFlacSelected) IsMp4Selected = true;
    }

    partial void OnIsMovSelectedChanged(bool value)
    {
        if (value) { IsMp3Selected = false; IsMp4Selected = false; IsWavSelected = false; IsFlacSelected = false; }
        else if (!IsMp4Selected && !IsMp3Selected && !IsWavSelected && !IsFlacSelected) IsMovSelected = true;
    }

    partial void OnIsMp3SelectedChanged(bool value)
    {
        if (value) { IsMp4Selected = false; IsMovSelected = false; IsWavSelected = false; IsFlacSelected = false; }
        else if (!IsMp4Selected && !IsMovSelected && !IsWavSelected && !IsFlacSelected) IsMp3Selected = true;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial bool IsWavSelected { get; set; }

    partial void OnIsWavSelectedChanged(bool value)
    {
        if (value) { IsMp4Selected = false; IsMovSelected = false; IsMp3Selected = false; IsFlacSelected = false; }
        else if (!IsMp4Selected && !IsMovSelected && !IsMp3Selected && !IsFlacSelected) IsWavSelected = true;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial bool IsFlacSelected { get; set; }

    partial void OnIsFlacSelectedChanged(bool value)
    {
        if (value) { IsMp4Selected = false; IsMovSelected = false; IsMp3Selected = false; IsWavSelected = false; }
        else if (!IsMp4Selected && !IsMovSelected && !IsMp3Selected && !IsWavSelected) IsFlacSelected = true;
    }

    [ObservableProperty]
    public partial ObservableCollection<VideoFormat> AvailableFormats { get; set; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial VideoFormat? SelectedFormat { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<AudioBitrate> AvailableAudioBitrates { get; set; } = new()
    {
        new AudioBitrate { Name = "Alta (320 kbps)", Value = "320" },
        new AudioBitrate { Name = "Padrão (192 kbps)", Value = "192" },
        new AudioBitrate { Name = "Baixa (128 kbps)", Value = "128" }
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaInfo))]
    public partial AudioBitrate? SelectedAudioBitrate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Speed { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Eta { get; set; } = string.Empty;

    public string ProgressText => $"{Math.Round(Progress, 1)}%";

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "Aguardando na fila...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenLocationVisibility))]
    [NotifyPropertyChangedFor(nameof(StatusColor))]
    public partial bool IsDownloadComplete { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusColor))]
    [NotifyPropertyChangedFor(nameof(CanRetryDownload))]
    [NotifyPropertyChangedFor(nameof(CanRetryAnalysis))]
    [NotifyPropertyChangedFor(nameof(RetryAnalysisVisibility))]
    [NotifyPropertyChangedFor(nameof(RetryDownloadVisibility))]
    [NotifyPropertyChangedFor(nameof(SaveAnotherCopyVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetryAnalysisCommand))]
    [NotifyCanExecuteChangedFor(nameof(RetryDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAnotherCopyCommand))]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    public partial bool IsError { get; set; }

    public Microsoft.UI.Xaml.Visibility ErrorVisibility => IsError ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Media.SolidColorBrush StatusColor => new Microsoft.UI.Xaml.Media.SolidColorBrush(
        IsError ? Microsoft.UI.Colors.Red :
        IsDownloadComplete ? Microsoft.UI.Colors.LightGreen :
        Microsoft.UI.Colors.LightGray);

    public Microsoft.UI.Xaml.Visibility OpenLocationVisibility => IsDownloadComplete ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetryDownload))]
    [NotifyPropertyChangedFor(nameof(RetryDownloadVisibility))]
    [NotifyPropertyChangedFor(nameof(SaveAnotherCopyVisibility))]
    [NotifyCanExecuteChangedFor(nameof(RetryDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAnotherCopyCommand))]
    public partial string DownloadedFolderPath { get; set; } = string.Empty;
    public string DownloadedFilePath { get; private set; } = string.Empty;
    public bool CanRetryAnalysis => !IsFetching && !IsDownloading && !IsQueueLocked && IsError && Metadata == null;
    public bool CanRetryDownload => !IsDownloading && !IsQueueLocked && IsError && Metadata != null && !string.IsNullOrWhiteSpace(DownloadedFolderPath);
    public Microsoft.UI.Xaml.Visibility RetryAnalysisVisibility => CanRetryAnalysis ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility RetryDownloadVisibility => CanRetryDownload && !HasFileConflict ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility SaveAnotherCopyVisibility => CanRetryDownload && HasFileConflict ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RetryDownloadVisibility))]
    [NotifyPropertyChangedFor(nameof(SaveAnotherCopyVisibility))]
    public partial bool HasFileConflict { get; set; }

    public Action<DownloadItemViewModel>? OnRemoveRequested { get; set; }
    public Func<DownloadItemViewModel, bool, Task>? OnRetryDownloadRequested { get; set; }

    public DownloadItemViewModel(string url, IDownloadService downloadService)
    {
        Url = url;
        _downloadService = downloadService;
        SelectedAudioBitrate = AvailableAudioBitrates[0];
    }

    public void CancelCurrentOperation()
    {
        _cts?.Cancel();
        _thumbnailCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanRetryAnalysis))]
    private async Task RetryAnalysisAsync() => await FetchMetadataAsync();

    [RelayCommand(CanExecute = nameof(CanRetryDownload))]
    private async Task RetryDownloadAsync()
    {
        if (OnRetryDownloadRequested is not null)
            await OnRetryDownloadRequested(this, false);
    }

    [RelayCommand(CanExecute = nameof(CanRetryDownload))]
    private async Task SaveAnotherCopyAsync()
    {
        if (OnRetryDownloadRequested is not null)
            await OnRetryDownloadRequested(this, true);
    }

    [RelayCommand(CanExecute = nameof(CanEditQueue))]
    private void Remove()
    {
        if (!CanEditQueue) return;
        CancelCurrentOperation();
        OnRemoveRequested?.Invoke(this);
    }

    [RelayCommand]
    private void OpenLocation()
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            if (File.Exists(DownloadedFilePath))
            {
                start.ArgumentList.Add("/select,");
                start.ArgumentList.Add(DownloadedFilePath);
            }
            else if (Directory.Exists(DownloadedFolderPath)) start.ArgumentList.Add(DownloadedFolderPath);
            else
            {
                StatusMessage = "O arquivo ou a pasta não está mais disponível.";
                return;
            }
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex, "Failed to reveal the downloaded media in Explorer");
            StatusMessage = "Não foi possível abrir o arquivo. Verifique se a pasta ainda existe.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditQueue))]
    private void PrepareAnotherDownload()
    {
        if (!CanEditQueue) return;
        IsDownloadComplete = false;
        IsError = false;
        Progress = 0;
        StatusMessage = "Selecione outro formato e baixe novamente.";
    }

    private static string GetFriendlyMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "O download falhou. Tente novamente.";
        }

        var normalized = message.Trim();
        if (normalized.Contains("Arquivo já existe", StringComparison.OrdinalIgnoreCase))
        {
            return "Já existe um arquivo com esse nome. O arquivo original foi mantido.";
        }

        if (normalized.Contains("pasta de destino", StringComparison.OrdinalIgnoreCase) || normalized.Contains("Não foi possível gravar", StringComparison.OrdinalIgnoreCase))
        {
            return "Não foi possível gravar na pasta selecionada. Verifique as permissões ou escolha outra pasta.";
        }

        if (normalized.Contains("Não foi possível localizar o arquivo final", StringComparison.OrdinalIgnoreCase))
        {
            return "O processo terminou, mas o arquivo final não foi localizado. Verifique a pasta de destino.";
        }

        if (normalized.StartsWith("A engine de download/mídia está indisponível:", StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        if (normalized.Contains("download cancelado", StringComparison.OrdinalIgnoreCase) || normalized.Contains("cancelado", StringComparison.OrdinalIgnoreCase))
        {
            return "Download cancelado pelo usuário.";
        }

        if (normalized.Contains("Requested format is not available", StringComparison.OrdinalIgnoreCase))
            return "Essa qualidade não está mais disponível. Escolha outra resolução e tente novamente.";
        if (normalized.Contains("HTTP Error 429", StringComparison.OrdinalIgnoreCase))
            return "O site limitou as solicitações. Aguarde alguns minutos e reduza os downloads simultâneos.";
        if (normalized.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase))
            return "O site recusou a mídia. Tente novamente para atualizar o link ou verifique a sessão.";
        if (normalized.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return "Tempo de conexão esgotado. Confira a rede e tente novamente.";
        return normalized.Length > 180 ? normalized.Substring(0, 177) + "..." : normalized;
    }

    public async Task FetchMetadataAsync()
    {
        if (IsFetching || IsDownloading || IsQueueLocked) return;
        IsFetching = true;
        IsError = false;
        StatusMessage = "Analisando link...";

        using var operation = new CancellationTokenSource();
        _cts = operation;

        try
        {
            var meta = await _downloadService.FetchMetadataAsync(Url, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (meta is null)
                throw new InvalidOperationException("O site não retornou informações desta mídia. Verifique o link e tente novamente.");

            var previousFormatId = _restoredPreferences?.VideoFormatId ?? SelectedFormat?.FormatId;
            Metadata = meta;
            var cleanFormats = meta.Formats
                .Where(f => f.HasVideo && !string.IsNullOrEmpty(f.Resolution) && f.Resolution != "audio only")
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Fps)
                .ThenBy(f => f.HasAudio ? 1 : 0)
                .ToList();

            var grouped = cleanFormats.GroupBy(f => f.Resolution).Select(g => g.First()).Take(15).ToList();
            AvailableFormats.Clear();
            foreach (var format in grouped)
                AvailableFormats.Add(format);

            SelectHeight();
            if (previousFormatId is not null)
                SelectedFormat = AvailableFormats.FirstOrDefault(format => format.FormatId == previousFormatId) ?? SelectedFormat;
            if (_restoredPreferences is { } savedPreferences)
            {
                var mediaKind = savedPreferences.Format is "MP3" or "WAV" or "FLAC"
                    ? DownloadPresetFormat.Mp3
                    : DownloadPresetFormat.Mp4;
                var resolution = DownloadPresetPolicy.ResolveFormat(
                    mediaKind == DownloadPresetFormat.Mp3 ? DownloadPreset.AudioMp3 : DownloadPreset.VideoMp4,
                    meta.Formats.Any(format => format.HasAudio),
                    meta.Formats.Any(format => format.HasVideo));
                if (resolution.Format != mediaKind)
                {
                    ApplySavedFormat(resolution.Format == DownloadPresetFormat.Mp3 ? "MP3" : "MP4");
                    PresetNotice = resolution.Notice ?? string.Empty;
                }
                else
                {
                    ApplySavedFormat(savedPreferences.Format);
                    SelectedAudioBitrate = AvailableAudioBitrates.FirstOrDefault(
                        bitrate => bitrate.Value == savedPreferences.AudioBitrate) ?? AvailableAudioBitrates[0];
                    PresetNotice = previousFormatId is not null && SelectedFormat?.FormatId != previousFormatId
                        ? "A qualidade salva não está mais disponível. Selecione uma das opções atuais."
                        : string.Empty;
                }
                _restoredPreferences = null;
            }
            else
            {
                ApplyPresetCompatibility(meta);
            }
            StatusMessage = "Pronto.";
            IsError = false;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Análise cancelada.";
            IsError = false;
        }
        catch (Exception ex)
        {
            StatusMessage = GetFriendlyMessage(ex.Message);
            IsError = true;
        }
        finally
        {
            if (ReferenceEquals(_cts, operation)) _cts = null;
            IsFetching = false;
        }
    }

    public async Task StartDownloadAsync(string destinationFolder, CancellationToken masterToken, bool saveAsNewCopy = false)
    {
        if (masterToken.IsCancellationRequested || IsFetching || IsDownloadComplete || Metadata == null)
        {
            return;
        }

        var lockAcquired = false;
        try
        {
            await _downloadLock.WaitAsync(masterToken);
            lockAcquired = true;

            if (IsFetching || IsDownloading || IsDownloadComplete || Metadata == null || masterToken.IsCancellationRequested)
            {
                return;
            }

            IsDownloading = true;
            IsError = false;
            HasFileConflict = false;
            Progress = 0;
            StatusMessage = "Iniciando download...";

            _cts?.Dispose();
            _cts = CancellationTokenSource.CreateLinkedTokenSource(masterToken);

            try
            {
                var isAudio = IsMp3Selected || IsWavSelected || IsFlacSelected;
                var formatId = isAudio ? "bestaudio" : SelectedFormat?.FormatId;
                var audioFormat = IsWavSelected ? "wav" : IsFlacSelected ? "flac" : "mp3";
                var audioBitrate = isAudio ? (SelectedAudioBitrate?.Value ?? "192") : "";
                var videoExt = IsMovSelected ? "mov" : "mp4";

                var progressHandler = new Progress<DownloadProgressInfo>(p =>
                {
                    if (!IsDownloading || IsDownloadComplete || IsError) return;
                    if (!p.Status.StartsWith("Pausado", StringComparison.Ordinal)) Progress = p.Percentage;
                    Speed = p.Speed;
                    Eta = p.Eta;
                    if (!string.IsNullOrEmpty(p.Status))
                    {
                        StatusMessage = p.Status;
                    }
                });

                DownloadedFolderPath = destinationFolder;

                // A progressive stream may be the only audio source, even when a
                // higher-resolution video-only stream is available.
                string? companionId = null;
                if (!isAudio && SelectedFormat is { } selected)
                {
                    var language = SettingsService.LoadSettings().Downloads.Language;
                    var audioFormats = Metadata.Formats.Where(f => f.HasAudio && !string.IsNullOrEmpty(f.FormatId)).ToList();
                    var preferred = language.Length == 0 ? null : audioFormats
                        .Where(f => f.Language?.StartsWith(language, StringComparison.OrdinalIgnoreCase) == true)
                        .OrderBy(f => f.HasVideo).ThenByDescending(f => f.Bitrate).FirstOrDefault();
                    if (preferred != null && preferred.FormatId != selected.FormatId)
                        companionId = preferred.FormatId;
                    else if (selected.HasAudio || audioFormats.Count == 0)
                        companionId = "";
                    else if (audioFormats.All(f => f.HasVideo))
                        companionId = audioFormats.OrderByDescending(f => f.Height).First().FormatId;
                }
                var resultPath = await _downloadService.DownloadAsync(
                    Url,
                    formatId ?? "best",
                    isAudio,
                    audioFormat,
                    audioBitrate,
                    videoExt,
                    destinationFolder,
                    progressHandler,
                    _cts.Token,
                    overwriteExistingFiles: false,
                    titleHint: Metadata.Title,
                    saveAsNewCopy: saveAsNewCopy,
                    companionId: companionId
                );

                if (string.IsNullOrWhiteSpace(resultPath) || !File.Exists(resultPath))
                    throw new FileNotFoundException("O download terminou sem um arquivo final válido.", resultPath);

                DownloadedFilePath = resultPath;
                DownloadedFolderPath = Path.GetDirectoryName(resultPath) ?? destinationFolder;
                StatusMessage = "Download concluído com sucesso.";
                Progress = 100;
                Speed = string.Empty;
                Eta = string.Empty;
                IsDownloadComplete = true;

                var historyItem = new HistoryItem
                {
                    Title = Metadata.Title,
                    Url = Url,
                    Thumbnail = Metadata.Thumbnail,
                    LocalFilePath = resultPath,
                    DownloadedAt = DateTime.Now
                };
                try
                {
                    await HistoryService.AddHistoryItemAsync(historyItem);
                }
                catch (JsonFilePersistenceException)
                {
                    StatusMessage = "Download concluído, mas não foi possível salvar o histórico. Verifique as permissões e o espaço disponível.";
                }
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Download cancelado pelo usuário.";
                IsError = false;
            }
            catch (DownloadFileConflictException ex)
            {
                HasFileConflict = true;
                StatusMessage = "Já existe um arquivo com esse nome. O original foi mantido.";
                IsError = true;
                AppLogger.LogWarning($"Download destination conflict: {Path.GetFileName(ex.Path)}");
            }
            catch (Exception ex)
            {
                var friendly = GetFriendlyMessage(ex.Message);
                StatusMessage = friendly;
                IsError = true;
                AppLogger.LogException(ex, "Download failed");
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
                IsDownloading = false;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (lockAcquired)
            {
                _downloadLock.Release();
            }
        }
    }
}
