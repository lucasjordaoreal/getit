using System.Text.Json;

namespace GetIt_App.Services;

// Avoid a second player request when downloading a video just analyzed by yt-dlp.
// Signed media URLs are short-lived. Never persist them or reuse them on retry.
public sealed class YouTubeAnalysisCache
{
    private const int MaxEntries = BatchUrlPolicy.MaximumLinks;
    private const int MaxCharacters = 32 * 1024 * 1024;
    private readonly Dictionary<string, (DateTimeOffset Created, string Json)> _entries = new();

    public void Remember(string url, JsonElement info, string json, DateTimeOffset now)
    {
        lock (_entries)
        {
            _entries.Remove(url);
            if (!MediaUrlPolicy.IsYouTubeVideoUrl(url) || json.Length > 2 * 1024 * 1024 ||
                !info.TryGetProperty("extractor", out var extractor) || !extractor.ValueEquals("youtube") ||
                !info.TryGetProperty("live_status", out var status) || !status.ValueEquals("not_live") ||
                !info.TryGetProperty("formats", out var formats) || formats.ValueKind != JsonValueKind.Array ||
                formats.GetArrayLength() == 0)
                return;

            foreach (var key in _entries.Where(pair => now - pair.Value.Created >= TimeSpan.FromMinutes(5))
                .Select(pair => pair.Key).ToArray())
                _entries.Remove(key);

            while (_entries.Count >= MaxEntries || _entries.Values.Sum(entry => entry.Json.Length) + json.Length > MaxCharacters)
                _entries.Remove(_entries.MinBy(entry => entry.Value.Created).Key);
            _entries[url] = (now, json);
        }
    }

    public string? Take(string url, DateTimeOffset now)
    {
        lock (_entries)
        {
            return _entries.Remove(url, out var entry) && now >= entry.Created &&
                now - entry.Created < TimeSpan.FromMinutes(5) ? entry.Json : null;
        }
    }
}
