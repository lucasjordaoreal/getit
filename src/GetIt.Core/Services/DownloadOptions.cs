using System.Globalization;
using System.Text.RegularExpressions;

namespace GetIt_App.Services;

public sealed class DownloadOptions
{
    public static readonly int[] Heights = [0, 2160, 1440, 1080, 720, 480, 360];
    public string Format { get; set; } = "MP4";
    public int Height { get; set; }
    public string Bitrate { get; set; } = "320";
    public int Parallelism { get; set; } = 1;
    public int LimitKib { get; set; }
    public string Language { get; set; } = "";
    public string Subtitles { get; set; } = "";
    public bool EmbedCover { get; set; } = true;
    public bool Notify { get; set; } = true;
    public bool MinimizeToTray { get; set; }
    public bool Remember { get; set; } = true;

    public bool Organize { get; set; }
    public string NamePattern { get; set; } = "{titulo}";
    public bool Hardware { get; set; } = true;
    public bool CheckHistory { get; set; } = true;
    public DownloadOptions Copy() => (DownloadOptions)MemberwiseClone();

    public void Normalize()
    {
        if (!DownloadPresetPolicy.SupportedFormats.Contains(Format)) Format = "MP4";
        if (Bitrate is not ("128" or "192" or "320")) Bitrate = "320";
        if (!Heights.Contains(Height)) Height = 0;
        Parallelism = Math.Clamp(Parallelism, 1, 4);
        LimitKib = Math.Clamp(LimitKib, 0, 1024000);
        if (string.IsNullOrWhiteSpace(NamePattern) || NamePattern.Length > 150) NamePattern = "{titulo}";
        Language = SafeLanguage(Language);
        Subtitles = SafeLanguage(Subtitles);
    }

    private static string SafeLanguage(string? value) =>
        value != null && Regex.IsMatch(value, @"\A[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8}){0,3}\z") ? value : "";

    public string Selector(string? formatId, bool audioOnly, bool mov)
    {
        var language = SafeLanguage(Language);
        var audio = (language.Length == 0 ? "" : $"bestaudio[language^={language}]/") +
            "bestaudio[format_note*=original]/bestaudio/best";
        if (audioOnly) return audio;
        var exact = !string.IsNullOrEmpty(formatId) && formatId != "best";
        var video = exact ? formatId : "bestvideo";
        // A muxed stream can supply audio when the site has no audio-only stream.
        // Never silently replace a specific video selection with a lower resolution.
        if (mov) return $"({(exact ? video : "bestvideo/best")}),({audio})";
        return $"{video}+({audio})/{(exact ? video : "best/bestvideo")}";
    }

    public IEnumerable<string> ExtraArguments(bool mp3, bool video)
    {
        if (LimitKib > 0)
        {
            yield return "--limit-rate";
            yield return LimitKib.ToString(CultureInfo.InvariantCulture) + "K";
        }
        if (mp3)
        {
            yield return "--embed-metadata";
            if (EmbedCover)
            {
                yield return "--embed-thumbnail";
                yield return "--convert-thumbnails";
                yield return "jpg";
            }
        }
        if (video && SafeLanguage(Subtitles).Length > 0)
        {
            yield return "--write-subs";
            yield return "--write-auto-subs";
            yield return "--sub-langs";
            yield return Subtitles;
            yield return "--sub-format";
            yield return "srt/vtt/best";
            yield return "--convert-subs";
            yield return "srt";
        }
        yield return "--continue";
        yield return "--retry-sleep";
        yield return "http:exp=1:8";
        yield return "--retry-sleep";
        yield return "fragment:exp=1:8";
    }

    public static int ChooseHeight(IEnumerable<int> heights, int limit)
    {
        var values = heights.Where(h => h > 0).ToArray();
        if (values.Length == 0) return 0;
        return values.Where(h => limit == 0 || h <= limit).DefaultIfEmpty(values.Min()).Max();
    }
}
