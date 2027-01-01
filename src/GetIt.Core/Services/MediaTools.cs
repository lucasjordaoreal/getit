using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GetIt_App.Services;

public static class MediaTools
{
    public static bool Audio(string format) => format is "MP3" or "FLAC" or "WAV" or "M4A" or "AAC" or "OPUS";
    public static bool Video(string format) => format is "MP4" or "MOV" or "MKV" or "WEBM";

    public static string SafeName(string? name)
    {
        var text = new string((name ?? "").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
        text = text.Trim().TrimEnd('.');
        if (text.Length > 140) text = text[..(char.IsHighSurrogate(text[139]) ? 139 : 140)].TrimEnd(' ', '.');
        if (text.Length == 0) return "download";
        return Regex.IsMatch(text, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)", RegexOptions.IgnoreCase)
            ? "_" + text : text;
    }

    public static string Name(string pattern, string title, string? author, string? id, string format) =>
        SafeName(Regex.Replace(pattern, @"\{(titulo|canal|id|formato|data)\}", m => m.Groups[1].Value switch
        {
            "titulo" => title,
            "canal" => author ?? "",
            "id" => id ?? "",
            "data" => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => format
        }));

    public static string Folder(string root, string format, string playlist, bool organize)
    {
        if (!organize) return root;
        if (!string.IsNullOrWhiteSpace(playlist)) return Path.Combine(root, "Playlists", SafeName(playlist));
        return Path.Combine(root, Audio(format) ? "Músicas" : Video(format) ? "Vídeos" : format == "JPG" ? "Capas" : "Legendas");
    }

    public static double? Seconds(string input)
    {
        var parts = input.Trim().Split(':');
        if (parts.Length > 3) return null;
        var result = 0d;
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int n) || (i > 0 && n > 59)) return null;
            result = result * 60 + n;
        }
        return result < 864000 ? result : null;
    }

    public static string Clock(double seconds) => $"{(int)seconds / 3600:00}:{(int)seconds / 60 % 60:00}:{(int)seconds % 60:00}";

    public static bool IsTransient(string message) => new[] { "timed out", "timeout", "temporary failure",
        "connection reset", "connection aborted", "unable to connect", "network is unreachable",
        "remote end closed", "getaddrinfo", "http error 502", "http error 503", "http error 504" }
        .Any(s => message.Contains(s, StringComparison.OrdinalIgnoreCase));

    public static void CheckSpace(string folder, double bytes)
    {
        if (bytes <= 0) return;
        var root = Path.GetPathRoot(Path.GetFullPath(folder));
        if (root is null || root.StartsWith(@"\\", StringComparison.Ordinal)) return;
        var drive = new DriveInfo(root);
        if (drive.IsReady && drive.AvailableFreeSpace < bytes)
            throw new IOException($"Espaço insuficiente. Há {drive.AvailableFreeSpace / 1e9:N2} GB livres para ≈ {bytes / 1e9:N2} GB.");
    }

    public static async Task<string> ConvertAsync(string ffmpeg, string source, string destination,
        double start, double? end, bool hardware, CancellationToken token, bool anotherCopy = false, string bitrate = "320")
    {
        var format = Path.GetExtension(destination).TrimStart('.').ToUpperInvariant();
        if (!Audio(format) && !Video(format)) throw new InvalidDataException("Formato inválido.");
        if (!File.Exists(source)) throw new FileNotFoundException("Arquivo de origem indisponível.");
        if (!double.IsFinite(start) || start < 0 || end is double limit && (!double.IsFinite(limit) || limit <= start))
            throw new InvalidDataException("Confira o início e o fim do trecho.");
        var folder = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        Directory.CreateDirectory(folder);
        if (!anotherCopy && File.Exists(destination)) throw new IOException("Já existe um arquivo com esse nome.");
        var temp = Path.Combine(folder, $".getit-{Guid.NewGuid():N}.{format.ToLowerInvariant()}");
        var codecs = format switch
        {
            "WEBM" => new[] { "libvpx-vp9" },
            "MP4" or "MOV" or "MKV" when hardware => new[] { "h264_nvenc", "h264_qsv", "h264_amf", "libx264" },
            _ => new[] { "libx264" }
        };
        try
        {
            foreach (var codec in codecs)
            {
                token.ThrowIfCancellationRequested();
                var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                void Add(params string[] args) { foreach (var arg in args) info.ArgumentList.Add(arg); }
                Add("-hide_banner", "-loglevel", "error", "-nostdin", "-n");
                if (start > 0) Add("-ss", start.ToString(CultureInfo.InvariantCulture));
                Add("-i", Path.GetFullPath(source));
                if (end.HasValue) Add("-t", (end.Value - start).ToString(CultureInfo.InvariantCulture));
                if (Video(format))
                {
                    Add("-map", "0:V:0", "-map", "0:a:0?", "-c:v", codec, "-pix_fmt", "yuv420p");
                    if (format == "WEBM") Add("-crf", "30", "-b:v", "0", "-row-mt", "1", "-cpu-used", "4", "-c:a", "libopus");
                    else Add("-c:a", "aac", "-b:a", "192k");
                }
                else
                {
                    Add("-vn", "-map", "0:a:0", "-c:a", format switch
                    {
                        "MP3" => "libmp3lame",
                        "OPUS" => "libopus",
                        "FLAC" => "flac",
                        "WAV" => "pcm_s16le",
                        _ => "aac"
                    });
                    if (format is not ("WAV" or "FLAC")) Add("-b:a", format == "MP3" ? bitrate + "k" : "192k");
                }
                Add(temp);
                using var process = Process.Start(info) ?? throw new IOException("Falha ao iniciar FFmpeg.");
                using var registration = token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(true); }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                });
                var errors = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync().ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (process.ExitCode == 0 && File.Exists(temp) && new FileInfo(temp).Length > 0)
                    return NonOverwritingFilePublisher.Move(temp, destination, anotherCopy);
                File.Delete(temp);
            }
            throw new InvalidDataException("O FFmpeg não conseguiu converter esta mídia. Verifique o formato, as faixas e o trecho.");
        }
        finally { File.Delete(temp); }
    }
}
