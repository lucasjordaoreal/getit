using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ComponentModel;
using GetIt_App;

namespace GetIt_App.Services;

public class HistoryItem : INotifyPropertyChanged
{
    private bool _isPlaying;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Thumbnail { get; set; } = string.Empty;
    public string LocalFilePath { get; set; } = string.Empty;
    public Guid Id { get; set; }
    public bool Favorite { get; set; }
    public long FileBytes { get; set; }
    public double? Duration { get; set; }
    [JsonIgnore]
    public string Details => string.Join("  ·  ", new[] { Path.GetExtension(LocalFilePath)?.TrimStart('.').ToUpperInvariant(),
        FileBytes > 0 ? $"{FileBytes / 1e6:N1} MB" : null, Duration is > 0 ? MediaTools.Clock(Duration.Value) : null }
        .Where(s => !string.IsNullOrEmpty(s)));
    [JsonIgnore]
    public string Star => Favorite ? "★" : "☆";
    [JsonIgnore]
    public DateTime LocalDay => (DownloadedAt.Kind == DateTimeKind.Utc ? DownloadedAt.ToLocalTime() : DownloadedAt).Date;
    [JsonIgnore]
    public string Day => LocalDay == DateTime.Today ? "Hoje" : LocalDay == DateTime.Today.AddDays(-1) ? "Ontem" : LocalDay.ToString("dd/MM/yyyy");
    [JsonIgnore]
    public bool StartsDay { get; set; }
    [JsonIgnore]
    public string Summary => $"{Day}  ·  {Details}";
    [JsonIgnore]
    public bool? Available { get; set; }
    public DateTime DownloadedAt { get; set; }

    [JsonIgnore]
    public bool IsFileMissing => !IsFileAvailable;

    [JsonIgnore]
    public bool IsFileAvailable => Available ?? File.Exists(LocalFilePath);

    [JsonIgnore]
    public string FileStatus => IsFileMissing ? "Arquivo não encontrado" : string.Empty;

    [JsonIgnore]
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value)
                return;

            _isPlaying = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayButtonText)));
        }
    }

    [JsonIgnore]
    public string PlayButtonText => MediaKind == HistoryMediaKind.Unknown && (Path.GetExtension(LocalFilePath)?.ToLowerInvariant() is ".jpg" or ".srt") ? "Abrir" : IsPlaying ? "Reproduzindo" : "Reproduzir";

    [JsonIgnore]
    public HistoryMediaKind MediaKind => HistoryFilterPolicy.GetMediaKind(LocalFilePath);

    [JsonIgnore]
    public string DownloadedAtDisplay
    {
        get
        {
            if (DownloadedAt == default)
                return string.Empty;

            var localTime = DownloadedAt.Kind switch
            {
                DateTimeKind.Utc => DownloadedAt.ToLocalTime(),
                DateTimeKind.Unspecified => DateTime.SpecifyKind(DownloadedAt, DateTimeKind.Local),
                _ => DownloadedAt
            };
            return localTime.ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR"));
        }
    }
}

public enum HistoryMediaKind
{
    Unknown,
    Video,
    Audio
}

public enum HistoryMediaFilter
{
    All,
    Videos,
    Audios
}

public static class HistoryFilterPolicy
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mpeg", ".mpg", ".wmv", ".ts"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma"
    };

    public static HistoryMediaKind GetMediaKind(string? path)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
            return HistoryMediaKind.Unknown;
        if (VideoExtensions.Contains(extension))
            return HistoryMediaKind.Video;
        if (AudioExtensions.Contains(extension))
            return HistoryMediaKind.Audio;
        return HistoryMediaKind.Unknown;
    }

    public static IReadOnlyList<HistoryItem> Filter(
        IEnumerable<HistoryItem> history,
        string? searchText,
        HistoryMediaFilter filter)
    {
        ArgumentNullException.ThrowIfNull(history);
        var search = searchText?.Trim();
        return history
            .Where(item => item is not null &&
                (string.IsNullOrEmpty(search) ||
                    item.Title?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                    item.Url?.Contains(search, StringComparison.OrdinalIgnoreCase) == true) &&
                (filter == HistoryMediaFilter.All ||
                    filter == HistoryMediaFilter.Videos && item.MediaKind == HistoryMediaKind.Video ||
                    filter == HistoryMediaFilter.Audios && item.MediaKind == HistoryMediaKind.Audio))
            .OrderByDescending(item => item.DownloadedAt)
            .ToArray();
    }
}

public static class HistoryService
{
    private static readonly AtomicJsonFileStore<List<HistoryItem>> Store = new(
        Path.Combine(AppInfo.AppDataDirectory, "history.json"),
        new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

    public static string? LastLoadWarning { get; private set; }

    public static void AcknowledgeLoadWarning() => LastLoadWarning = null;

    public static async Task<List<HistoryItem>> LoadHistoryAsync()
    {
        try
        {
            var result = await Store.LoadAsync(static () => new List<HistoryItem>());
            SetRecoveryWarning(result.WasRecovered);
            return result.Value;
        }
        catch (JsonFilePersistenceException exception)
        {
            AppLogger.LogException(exception, "Failed to load history");
            LastLoadWarning = "O histórico não pôde ser recuperado. O arquivo original foi preservado; verifique os arquivos de backup na pasta de dados do GetIt.";
            return [];
        }
    }

    public static async Task SaveHistoryAsync(List<HistoryItem> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        try
        {
            var result = await Store.SaveAsync(history);
            SetRecoveryWarning(result.WasRecovered);
        }
        catch (JsonFilePersistenceException exception)
        {
            AppLogger.LogException(exception, "Failed to save history");
            throw;
        }
    }

    public static async Task AddHistoryItemAsync(HistoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            var result = await Store.UpdateAsync(history =>
            {
                item.Id = Guid.NewGuid();
                history.Insert(0, item);
                // Keep favorites even when the rolling list reaches its normal limit.
                var regular = 0;
                history.RemoveAll(entry => !entry.Favorite && ++regular > 100);
                return history;
            }, static () => new List<HistoryItem>());
            SetRecoveryWarning(result.WasRecovered);
        }
        catch (JsonFilePersistenceException exception)
        {
            AppLogger.LogException(exception, "Failed to add an item to history");
            throw;
        }
    }

    public static async Task EditAsync(IReadOnlyCollection<HistoryItem> selected, Action<HistoryItem>? update)
    {
        await Store.UpdateAsync(history =>
        {
            foreach (var entry in history.ToArray())
            {
                if (!selected.Any(i => i.Id != Guid.Empty ? i.Id == entry.Id :
                    i.LocalFilePath == entry.LocalFilePath && i.Url == entry.Url && i.DownloadedAt == entry.DownloadedAt)) continue;
                if (update == null) history.Remove(entry);
                else { update(entry); if (entry.Id == Guid.Empty) entry.Id = Guid.NewGuid(); }
            }
            return history;
        }, static () => new List<HistoryItem>());
    }

    public static Task ClearHistoryAsync() => SaveHistoryAsync([]);

    private static void SetRecoveryWarning(bool wasRecovered)
    {
        if (wasRecovered)
        {
            AppLogger.LogWarning("The download history was recovered from a local recovery file.");
            LastLoadWarning = "O histórico foi recuperado de uma cópia local. Confira os registros recentes.";
        }
    }
}
