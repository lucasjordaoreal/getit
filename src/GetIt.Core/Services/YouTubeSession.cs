using System.Globalization;

namespace GetIt_App.Services;

public sealed class YouTubeSession : IDisposable
{
    private const string Header = "# Netscape HTTP Cookie File";
    private const string InvalidFile = "Selecione um cookies.txt válido do YouTube no formato Netscape ou remova o arquivo em Configurações.";
    private readonly string? _cookieFile;
    private readonly bool _isYouTube;

    public bool Unavailable { get; private set; }
    public bool HasCookies => _cookieFile is not null;

    public YouTubeSession(string url, string? cookiesPath)
    {
        _isYouTube = Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme is "https" or "http" &&
            (uri.Host == "youtu.be" || IsYouTubeDomain(uri.Host));
        if (!_isYouTube || string.IsNullOrWhiteSpace(cookiesPath)) return;

        // yt-dlp writes the cookie jar back on exit. Isolate concurrent operations
        // and never give it the original file or cookies belonging to other sites.
        List<string> rows;
        try { rows = ReadCookies(cookiesPath); }
        catch (InvalidDataException)
        {
            Unavailable = true;
            return;
        }
        try
        {
            _cookieFile = Path.GetTempFileName();
            File.WriteAllLines(_cookieFile, rows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dispose();
            throw new InvalidOperationException("Não foi possível preparar a sessão do YouTube. Verifique a pasta temporária.");
        }
    }

    private static bool IsYouTubeDomain(string host) =>
        host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);

    public static void Validate(string path) => ReadCookies(path);

    private static List<string> ReadCookies(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > 2 * 1024 * 1024) throw new InvalidDataException(InvalidFile);
            using var reader = new StreamReader(file);
            if (reader.ReadLine() is not (Header or "# HTTP Cookie File"))
                throw new InvalidDataException(InvalidFile);

            var rows = new List<string> { Header };
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            while (reader.ReadLine() is { } line)
            {
                const string httpOnly = "#HttpOnly_";
                if (line.StartsWith(httpOnly, StringComparison.Ordinal)) line = line[httpOnly.Length..];
                if (line.StartsWith('#') || string.IsNullOrWhiteSpace(line)) continue;
                var fields = line.Split('\t');
                if (fields.Length != 7 || !IsYouTubeDomain(fields[0].TrimStart('.')) ||
                    fields[1] != (fields[0].StartsWith('.') ? "TRUE" : "FALSE") ||
                    fields[3] is not ("TRUE" or "FALSE") || string.IsNullOrEmpty(fields[5]) ||
                    !long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var expires) ||
                    (expires != 0 && expires <= now)) continue;
                rows.Add(line);
            }
            return rows.Count > 1 ? rows : throw new InvalidDataException(InvalidFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException(InvalidFile);
        }
    }

    public void AddArguments(ICollection<string> arguments)
    {
        if (_cookieFile is null) return;
        arguments.Add("--cookies");
        arguments.Add(_cookieFile);
    }

    public string FormatError(string error)
    {
        if (!_isYouTube || !(error.Contains("--cookies", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("sign in to confirm", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("login required", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("cookie file", StringComparison.OrdinalIgnoreCase)))
            return error;

        if (Unavailable)
            return "O arquivo de cookies expirou ou não está disponível. Atualize-o em Configurações > Cookies do YouTube.";
        return HasCookies
            ? "O YouTube não aceitou a sessão. Verifique o acesso ao vídeo e atualize o arquivo em Configurações > Cookies do YouTube."
            : "O YouTube pediu login. Atualize o yt-dlp e tente novamente. Se necessário, selecione seu cookies.txt em Configurações > Cookies do YouTube.";
    }

    public void Dispose()
    {
        if (_cookieFile is null) return;
        try { File.Delete(_cookieFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.LogWarning("Could not delete the temporary YouTube cookie file.");
        }
    }
}
