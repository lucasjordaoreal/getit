using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using GetIt_App.Models;

namespace GetIt_App.Services;

public sealed record TransferPlan(Guid Id, double Start, double? End, bool Restore, DownloadOptions Options)
{
    public bool RetainOnStop { get; set; }
}

public interface IDownloadService
{
    Task<VideoMetadata?> FetchMetadataAsync(string url, CancellationToken cancellationToken = default);
    Task<string?> DownloadAsync(string url, string formatId, bool isAudioOnly, string audioFormat, string audioBitrate, string videoExt, string downloadDir, IProgress<DownloadProgressInfo> progress, CancellationToken cancellationToken = default, bool overwriteExistingFiles = false, string? titleHint = null, bool saveAsNewCopy = false, string? companionId = null, TransferPlan? plan = null);
}

public sealed class DownloadFileConflictException(string path)
    : IOException($"Arquivo já existe e não será sobrescrito: {path}")
{
    public string Path { get; } = path;
}

public interface IDownloadEngineHealthProvider
{
    Task<string?> GetEngineProblemAsync(CancellationToken cancellationToken = default);
}

public interface IPlaylistPreviewService
{
    Task<PlaylistPreview?> FetchPlaylistPreviewAsync(string url, CancellationToken cancellationToken = default);
}

public partial class DownloadService : IDownloadService, IDownloadEngineHealthProvider, IPlaylistPreviewService
{
    [GeneratedRegex(@"\[download\]\s+(?<percent>\d+\.\d+)%\s+of\s+.*?\s+at\s+(?<speed>.*?)\s+ETA\s+(?<eta>.*)")]
    private static partial Regex ProgressDetailedRegex();

    [GeneratedRegex(@"\[download\]\s+(?<percent>\d+\.\d+)%")]
    private static partial Regex ProgressSimpleRegex();

    [GeneratedRegex(@"Destination:\s+(?<path>.+)")]
    private static partial Regex DestinationRegex();

    [GeneratedRegex(@"Merging formats into\s+""(?<path>.+)""")]
    private static partial Regex MergerRegex();

    [GeneratedRegex(@"^([\d\.]+)(KiB/s|MiB/s|GiB/s|B/s)$")]
    private static partial Regex SpeedUnitRegex();

    private static string ConvertSpeedToDecimalPrefix(string speedStr)
    {
        var match = SpeedUnitRegex().Match(speedStr);
        if (match.Success && double.TryParse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out double val))
        {
            string unit = match.Groups[2].Value;
            double bytesPerSecond = val;
            if (unit == "KiB/s") bytesPerSecond = val * 1024;
            else if (unit == "MiB/s") bytesPerSecond = val * 1048576;
            else if (unit == "GiB/s") bytesPerSecond = val * 1073741824;

            if (bytesPerSecond >= 1000000000)
                return $"{(bytesPerSecond / 1000000000):F2} GB/s";
            if (bytesPerSecond >= 1000000)
                return $"{(bytesPerSecond / 1000000):F2} MB/s";
            if (bytesPerSecond >= 1000)
                return $"{(bytesPerSecond / 1000):F2} KB/s";

            return $"{bytesPerSecond:F0} B/s";
        }
        return speedStr;
    }

    private static readonly SemaphoreSlim MetadataSlots = new(3, 3);
    public TransferGate Transfers { get; } = new();
    private static readonly EngineValidationCache YtCheck = new();
    private static readonly EngineValidationCache FfmpegCheck = new();
    private static readonly EngineValidationCache DenoCheck = new();
    private readonly YouTubeAnalysisCache _analysis = new();
    private const string FinalPathMarker = "GETIT_FINAL_PATH:";
    private const string PostProcessingMarker = "GETIT_POSTPROCESSING:";

    private static void TerminateProcess(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { /* The process has not started or has already exited. */ }
        catch (Exception ex) { AppLogger.LogException(ex, "Failed to stop the media process tree"); }
    }

    private static async Task StopProcessAsync(Process process)
    {
        TerminateProcess(process);
        try
        {
            using var waitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(waitTimeout.Token);
        }
        catch (InvalidOperationException) { }
        catch (OperationCanceledException) { AppLogger.LogWarning("Media process did not exit within the cancellation timeout."); }
    }

    private static string EngineBinPath => ResolveBinPath();

    private static string FfmpegBinPath
    {
        get
        {
            var configuredPath = SettingsService.LoadSettings().FfmpegBinPath;
            if (string.IsNullOrWhiteSpace(configuredPath))
            {
                return ResolveBinPath();
            }

            try
            {
                return Path.GetFullPath(configuredPath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                AppLogger.LogException(exception, "Configured FFmpeg folder is not a valid path");
                return configuredPath;
            }
        }
    }

    private static string DenoBinPath
    {
        get
        {
            var configuredPath = SettingsService.LoadSettings().DenoBinPath;
            if (string.IsNullOrWhiteSpace(configuredPath))
            {
                return ResolveBinPath();
            }

            try
            {
                return Path.GetFullPath(configuredPath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                AppLogger.LogException(exception, "Configured Deno folder is not a valid path");
                return configuredPath;
            }
        }
    }

    internal static string FfmpegPath => Path.Combine(FfmpegBinPath, "ffmpeg.exe");

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var cleaned = path.Trim();
        if (cleaned.StartsWith('"') && cleaned.EndsWith('"') && cleaned.Length >= 2)
            cleaned = cleaned[1..^1];

        return cleaned;
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "download";

        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray()).Trim();
        sanitized = string.Join(" ", sanitized.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));

        return string.IsNullOrWhiteSpace(sanitized) ? "download" : sanitized;
    }

    private static string GetFallbackTargetPath(string downloadDir, string extension, string? titleHint)
    {
        var targetDir = Path.GetFullPath(downloadDir);
        var safeTitle = SanitizeFileName(titleHint ?? "download");
        var safeExt = string.IsNullOrWhiteSpace(extension) ? "mp4" : extension.TrimStart('.');
        return Path.Combine(targetDir, $"{safeTitle}.{safeExt}");
    }

    private static void ValidateDownloadDirectory(string downloadDir)
    {
        if (string.IsNullOrWhiteSpace(downloadDir))
            throw new DirectoryNotFoundException("A pasta de destino não foi informada.");

        var fullPath = Path.GetFullPath(downloadDir);
        if (File.Exists(fullPath))
            throw new IOException($"O caminho de destino '{fullPath}' é um arquivo e não uma pasta.");

        Directory.CreateDirectory(fullPath);

        var probePath = Path.Combine(fullPath, $".{AppInfo.ProductName}_write_test_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probePath, "write-test");
        }
        catch (Exception ex)
        {
            throw new IOException($"Não foi possível gravar na pasta de destino '{fullPath}'.", ex);
        }
        finally
        {
            if (File.Exists(probePath))
            {
                File.Delete(probePath);
            }
        }
    }

    private sealed record MovInputs(string Video, string? Audio, bool HasEmbeddedAudio);

    private async Task<MovInputs> ResolveMovInputsAsync(IEnumerable<string> candidates,
        string sourceDirectory, CancellationToken cancellationToken)
    {
        var paths = DownloadOutputResolver.GetProducedFiles(candidates, sourceDirectory);
        var videoCandidates = new List<(string Path, bool HasAudio)>();
        var audioCandidates = new List<string>();
        foreach (var path in paths)
        {
            var tracks = await ReadMediaTracksAsync(path, cancellationToken);
            if (tracks.Video) videoCandidates.Add((path, tracks.Audio));
            else if (tracks.Audio) audioCandidates.Add(path);
        }

        if (videoCandidates.Count == 0)
            throw new FileNotFoundException("Não foi possível localizar a faixa de vídeo para conversão.", sourceDirectory);
        if (videoCandidates.Count > 1)
            throw new InvalidDataException("Mais de uma faixa de vídeo foi produzida pela mesma operação de download.");
        if (audioCandidates.Count > 1)
            throw new InvalidDataException("Mais de uma faixa de áudio foi produzida pela mesma operação de download.");

        var video = videoCandidates[0];
        return new MovInputs(video.Path, audioCandidates.FirstOrDefault(), video.HasAudio);
    }

    private async Task<string> ConvertMovInputsAsync(MovInputs inputs, IEnumerable<string> downloadedPaths,
        string sourceDirectory, string downloadDir, string? titleHint, bool overwriteExistingFiles, bool saveAsNewCopy,
        IProgress<DownloadProgressInfo>? progress, CancellationToken cancellationToken)
    {
        var targetName = !string.IsNullOrWhiteSpace(titleHint)
            ? SanitizeFileName(titleHint)
            : Regex.Replace(Path.GetFileNameWithoutExtension(inputs.Video), @"\.f[^.]+$", string.Empty);
        targetName = targetName.TrimEnd(' ', '.');
        if (targetName.Length > 160)
        {
            var length = char.IsHighSurrogate(targetName[159]) ? 159 : 160;
            targetName = targetName[..length].TrimEnd(' ', '.');
        }
        if (string.IsNullOrWhiteSpace(targetName)) targetName = "download";
        var deviceName = targetName.Split('.')[0].ToUpperInvariant();
        if (deviceName is "CON" or "PRN" or "AUX" or "NUL"
            || (deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal) || deviceName.StartsWith("LPT", StringComparison.Ordinal))
                && deviceName[3] is >= '1' and <= '9')) targetName = "_" + targetName;
        var target = Path.Combine(downloadDir, targetName + ".mov");
        var converter = new FfmpegVideoConverter(FfmpegPath, SettingsService.LoadSettings().Downloads.Hardware ? null : Array.Empty<string>());
        var conversionProgress = new Progress<VideoConversionProgress>(update => progress?.Report(new DownloadProgressInfo
        {
            Percentage = update.Percentage,
            Status = update.Status,
            Speed = string.Empty,
            Eta = string.Empty
        }));
        var converted = await converter.ConvertToMovAsync(inputs.Video, target, overwriteExistingFiles, conversionProgress, cancellationToken,
            audioSourcePath: inputs.Audio, saveAsNewCopy: saveAsNewCopy);
        try
        {
            var ownedDirectory = Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var source in downloadedPaths.Append(inputs.Video).Append(inputs.Audio ?? inputs.Video).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFullPath(source).StartsWith(ownedDirectory, StringComparison.OrdinalIgnoreCase) && File.Exists(source))
                    File.Delete(source);
            }
            if (!Directory.EnumerateFileSystemEntries(sourceDirectory).Any()) Directory.Delete(sourceDirectory);
        }
        catch (IOException ex) { AppLogger.LogWarning($"Intermediate cleanup deferred: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { AppLogger.LogWarning($"Intermediate cleanup deferred: {ex.Message}"); }
        return converted;
    }

    private sealed class TemporaryDownloadDirectory : IDisposable
    {
        public string Path { get; }
        public bool Keep { get; set; }

        private readonly FileStream _lease;
        private readonly TransferPlan? _plan;
        private readonly CancellationToken _token;
        public TemporaryDownloadDirectory(string downloadDirectory, TransferPlan? plan, string identity, CancellationToken token)
        {
            _plan = plan;
            _token = token;
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
            var root = System.IO.Path.Combine(downloadDirectory, ".getit-work");
            Path = System.IO.Path.Combine(root, $"{plan?.Id ?? Guid.NewGuid():N}-{key}");
            Directory.CreateDirectory(Path);
            if (new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                new DirectoryInfo(Path).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("A pasta temporária não pode ser um atalho.");
            _lease = new FileStream(System.IO.Path.Combine(Path, ".getit-lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        public void Dispose()
        {
            _lease.Dispose();
            if (Keep || (_token.IsCancellationRequested && (_plan?.RetainOnStop == true || _plan?.Restore == true))) return;
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }

                var workDirectory = Directory.GetParent(Path);
                if (workDirectory is not null && !Directory.EnumerateFileSystemEntries(workDirectory.FullName).Any())
                {
                    Directory.Delete(workDirectory.FullName);
                }
            }
            catch (IOException ex)
            {
                AppLogger.LogWarning($"Temporary download cleanup deferred: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLogger.LogWarning($"Temporary download cleanup deferred: {ex.Message}");
            }
        }
    }

    private async Task<(bool Video, bool Audio)> ReadMediaTracksAsync(string path, CancellationToken cancellationToken)
    {
        var ffprobe = Path.Combine(FfmpegBinPath, "ffprobe.exe");
        var start = new ProcessStartInfo(ffprobe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { "-v", "error", "-show_entries", "stream=codec_type", "-of", "json", path })
            start.ArgumentList.Add(argument);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var process = new Process { StartInfo = start };
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            process.Start();
            using var registration = timeout.Token.Register(() => TerminateProcess(process));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token));
            if (process.ExitCode != 0) throw new InvalidOperationException($"Não foi possível identificar as faixas de mídia: {error.Result.Trim()}");
            using var document = JsonDocument.Parse(output.Result);
            var types = document.RootElement.GetProperty("streams").EnumerateArray()
                .Select(stream => stream.GetProperty("codec_type").GetString()).ToArray();
            return (types.Contains("video"), types.Contains("audio"));
        }
        catch (OperationCanceledException)
        {
            await StopProcessAsync(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("A identificação das faixas demorou demais. Tente novamente.");
        }
        catch
        {
            await StopProcessAsync(process);
            throw;
        }
    }

    public static string ResolveBinPath()
    {
        var envPath = Environment.GetEnvironmentVariable("GETIT_ENGINE_BIN");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            try
            {
                return Path.GetFullPath(envPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                AppLogger.LogException(ex, "GETIT_ENGINE_BIN is not a valid path");
            }
        }

        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "Engine", "Bin"),
            Path.Combine(baseDir, "Bin"),
            baseDir
        };
        var dirInfo = new DirectoryInfo(baseDir);
        while (dirInfo != null)
        {
            candidates.Add(Path.Combine(dirInfo.FullName, "Engine", "Bin"));
            dirInfo = dirInfo.Parent;
        }

        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Engine", "Bin"));
        var availableDirectory = candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select((path, index) => new
            {
                Path = path,
                Index = index,
                Score = Directory.Exists(path) ? GetEngineComponentScore(path) : -1
            })
            .Where(candidate => candidate.Score >= 0)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Index)
            .FirstOrDefault();
        if (availableDirectory is not null)
        {
            return availableDirectory.Path;
        }

        return Path.Combine(baseDir, "Engine", "Bin");
    }

    public DownloadService()
    {
    }

    private static int GetEngineComponentScore(string directory)
    {
        var score = 0;
        foreach (var component in new[] { "yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe" })
        {
            if (File.Exists(Path.Combine(directory, component)))
            {
                score += component == "yt-dlp.exe" ? 5 : 2;
            }
        }

        return score;
    }

    public async Task<string?> GetEngineProblemAsync(CancellationToken cancellationToken = default)
    {
        var issues = await CheckEngineAsync(
            includeFfmpeg: true,
            includeFfprobe: true,
            cancellationToken: cancellationToken,
            includeDeno: true);
        return issues.Count == 0 ? null : FormatEngineIssues(issues);
    }

    private async Task EnsureEngineAvailableAsync(bool includeFfprobe, CancellationToken cancellationToken)
    {
        var issues = await CheckEngineAsync(
            includeFfmpeg: true,
            includeFfprobe: includeFfprobe,
            cancellationToken: cancellationToken);
        if (issues.Count > 0)
        {
            throw new InvalidOperationException(FormatEngineIssues(issues));
        }
    }

    private static async Task<IReadOnlyList<DownloadEngineIssue>> CheckEngineAsync(
        bool includeFfmpeg,
        bool includeFfprobe,
        CancellationToken cancellationToken,
        bool includeDeno = false)
    {
        var yt = Path.Combine(EngineBinPath, "yt-dlp.exe");
        var issues = new List<DownloadEngineIssue>();
        issues.AddRange(await YtCheck.CheckAsync([yt], async token =>
        {
            var issue = await DownloadEngineHealthCheck.CheckExecutableAsync(
                "yt-dlp.exe", yt, new[] { "--ignore-config", "--version" }, token);
            return issue is null ? Array.Empty<DownloadEngineIssue>() : new[] { issue };
        }, cancellationToken));
        if (includeFfmpeg || includeFfprobe)
        {
            var path = FfmpegBinPath;
            issues.AddRange(await FfmpegCheck.CheckAsync(
                [Path.Combine(path, "ffmpeg.exe"), Path.Combine(path, "ffprobe.exe")],
                token => FfmpegEngineValidator.ValidateDirectoryAsync(path, token), cancellationToken));
        }
        if (includeDeno)
        {
            var path = DenoBinPath;
            issues.AddRange(await DenoCheck.CheckAsync([Path.Combine(path, "deno.exe")],
                token => DenoEngineValidator.ValidateDirectoryAsync(path, token), cancellationToken));
        }
        return issues;
    }

    private static string FormatEngineIssues(IReadOnlyList<DownloadEngineIssue> issues)
    {
        if (issues.Count == 0)
        {
            return string.Empty;
        }

        var details = string.Join(Environment.NewLine, issues.Select(issue =>
            $"{issue.Component}: {issue.Reason} ({issue.Path})"));
        return $"A engine de download/mídia está indisponível:{Environment.NewLine}{details}{Environment.NewLine}" +
            "Use Configurar automaticamente para obter FFmpeg/FFprobe e Deno dos releases fixos, ou selecione instalações existentes em Configurações. " +
            "O yt-dlp deve estar disponível em Engine\\Bin.";
    }

    private static ProcessStartInfo CreateProcessStartInfo(YouTubeSession session, IEnumerable<string> arguments)
    {
        var binPath = EngineBinPath;
        var ytdlpPath = Path.Combine(binPath, "yt-dlp.exe");
        var ffmpegBinPath = FfmpegBinPath;
        var denoBinPath = DenoBinPath;

        var psi = new ProcessStartInfo
        {
            FileName = ytdlpPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = binPath,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        session.AddArguments(psi.ArgumentList);
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        // Force yt-dlp to output UTF-8
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        // Add bin path to PATH so yt-dlp can find node.exe or deno.exe
        var currentPath = Environment.GetEnvironmentVariable("PATH");
        psi.Environment["PATH"] = DownloadEngineEnvironment.BuildChildPath(
            binPath, ffmpegBinPath, denoBinPath, currentPath);
        return psi;
    }

    public async Task<PlaylistPreview?> FetchPlaylistPreviewAsync(string url, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        await MetadataSlots.WaitAsync(cancellationToken);
        try
        {
            var issues = await CheckEngineAsync(
                includeFfmpeg: false,
                includeFfprobe: false,
                cancellationToken: cancellationToken);
            if (issues.Count > 0)
                throw new InvalidOperationException(FormatEngineIssues(issues));

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var previewPlaylistItems = string.Join(
                ",",
                Enumerable.Range(1, PlaylistPreviewPolicy.MaximumPreviewItems + 1));
            using var session = new YouTubeSession(url, SettingsService.LoadSettings().YouTubeCookiesPath);
            var processStartInfo = CreateProcessStartInfo(session, new[]
            {
                "--ignore-config", "--force-ipv4", "--yes-playlist", "--flat-playlist",
                "--playlist-items", previewPlaylistItems,
                "--no-warnings", "--socket-timeout", "20", "--retries", "2", "--extractor-retries", "1",
                "--encoding", "UTF-8", "-J", "--", url
            });
            using var process = new Process { StartInfo = processStartInfo };
            try
            {
                timeout.Token.ThrowIfCancellationRequested();
                process.Start();
                using var registration = timeout.Token.Register(() => TerminateProcess(process));
                var outputTask = ReadProcessOutputAsync(
                    process.StandardOutput,
                    8 * 1024 * 1024,
                    timeout.Token,
                    onLimitExceeded: () => TerminateProcess(process));
                var errorTask = ReadProcessOutputAsync(process.StandardError, 64 * 1024, timeout.Token, truncate: true);
                await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(timeout.Token));

                var (jsonOutput, outputTruncated) = outputTask.Result;
                var (errorOutput, _) = errorTask.Result;
                if (outputTruncated)
                    throw new InvalidDataException("A resposta da playlist excedeu o limite de memória permitido.");
                if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(jsonOutput))
                {
                    var message = string.IsNullOrWhiteSpace(errorOutput)
                        ? "Não foi possível ler esta playlist. Ela pode estar vazia, indisponível ou não ser compatível com o yt-dlp."
                        : session.FormatError(errorOutput.Trim());
                    throw new InvalidOperationException(message);
                }

                try
                {
                    return PlaylistPreviewPolicy.Parse(jsonOutput);
                }
                catch (System.Text.Json.JsonException exception)
                {
                    throw new InvalidDataException("A engine retornou metadados incompletos ou inválidos para esta playlist.", exception);
                }
            }
            catch (OperationCanceledException)
            {
                await StopProcessAsync(process);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("A leitura da playlist demorou demais. Verifique sua conexão e tente novamente.");
            }
            catch
            {
                await StopProcessAsync(process);
                throw;
            }
        }
        finally
        {
            MetadataSlots.Release();
        }
    }

    private static async Task<(string Text, bool WasTruncated)> ReadProcessOutputAsync(
        StreamReader reader,
        int maximumCharacters,
        CancellationToken cancellationToken,
        bool truncate = false,
        Action? onLimitExceeded = null)
    {
        var output = new StringBuilder(Math.Min(maximumCharacters, 16 * 1024));
        var buffer = new char[8192];
        var wasTruncated = false;
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (count == 0)
                return (output.ToString(), wasTruncated);

            var remaining = maximumCharacters - output.Length;
            if (count > remaining && !wasTruncated)
            {
                wasTruncated = true;
                if (!truncate)
                    onLimitExceeded?.Invoke();
            }

            if (remaining > 0)
                output.Append(buffer, 0, Math.Min(count, remaining));
        }
    }

    public async Task<VideoMetadata?> FetchMetadataAsync(string url, CancellationToken cancellationToken = default)
    {
        // Limit metadata subprocesses when several links are added together.
        await MetadataSlots.WaitAsync(cancellationToken);
        try
        {
            var issues = await CheckEngineAsync(
                includeFfmpeg: false,
                includeFfprobe: false,
                cancellationToken: cancellationToken);
            if (issues.Count > 0)
            {
                throw new InvalidOperationException(FormatEngineIssues(issues));
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            using var session = new YouTubeSession(url, SettingsService.LoadSettings().YouTubeCookiesPath);
            var processStartInfo = CreateProcessStartInfo(session, new[]
            {
                "--ignore-config", "--force-ipv4", "--no-playlist", "--playlist-items", "1",
                "--no-warnings", "--socket-timeout", "20", "--retries", "2", "--extractor-retries", "1",
                "--encoding", "UTF-8", "-J", "--", url
            });
            using var process = new Process { StartInfo = processStartInfo };
            try
            {
                timeout.Token.ThrowIfCancellationRequested();
                process.Start();
                using var registration = timeout.Token.Register(() => TerminateProcess(process));
                var outputTask = ReadProcessOutputAsync(process.StandardOutput, 32 * 1024 * 1024, timeout.Token,
                    onLimitExceeded: () => TerminateProcess(process));
                var errorTask = ReadProcessOutputAsync(process.StandardError, 64 * 1024, timeout.Token, truncate: true);
                await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(timeout.Token));
                var (jsonOutput, truncated) = outputTask.Result;
                if (truncated) throw new InvalidDataException("A resposta deste link excedeu o limite de memória.");
                var errorOutput = errorTask.Result.Text;
                if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(jsonOutput))
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(errorOutput)
                        ? "Não foi possível analisar o link. Verifique o endereço e tente novamente."
                        : session.FormatError(errorOutput.Trim()));

                using var document = JsonDocument.Parse(jsonOutput);
                if (document.RootElement.TryGetProperty("_type", out var type) && type.GetString() is "playlist" or "multi_video")
                    throw new InvalidOperationException("Adicione o link de um vídeo individual. Listas de reprodução não são adicionadas como um único item.");
                var metadata = document.RootElement.Deserialize<VideoMetadata>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidOperationException("O site não retornou informações desta mídia.");
                if (!session.HasCookies)
                    _analysis.Remember(url, document.RootElement, jsonOutput, DateTimeOffset.UtcNow);
                return metadata;
            }
            catch (OperationCanceledException)
            {
                await StopProcessAsync(process);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("A análise demorou demais. Verifique sua conexão e tente novamente.");
            }
            catch
            {
                await StopProcessAsync(process);
                throw;
            }
        }
        finally { MetadataSlots.Release(); }
    }

    public async Task<string?> DownloadAsync(string url, string formatId, bool isAudioOnly, string audioFormat, string audioBitrate, string videoExt, string downloadDir, IProgress<DownloadProgressInfo> progress, CancellationToken cancellationToken = default, bool overwriteExistingFiles = false, string? titleHint = null, bool saveAsNewCopy = false, string? companionId = null, TransferPlan? plan = null)
    {
        var options = plan?.Options ?? SettingsService.LoadSettings().Downloads;
        var format = (isAudioOnly ? audioFormat : videoExt).TrimStart('.').ToUpperInvariant();
        if (!DownloadPresetPolicy.SupportedFormats.Contains(format)) throw new ArgumentException("Formato inválido.");
        var sidecar = format is "JPG" or "SRT";
        var clip = plan is not null && (plan.Start > 0 || plan.End != null) && !sidecar;
        var transcode = clip || format is "WEBM" or "AAC";
        var normalizedAudioFormat = audioFormat.Trim().ToLowerInvariant();
        var targetExtension = format.ToLowerInvariant();
        var intermediate = transcode && !isAudioOnly ? "mkv" : targetExtension;
        var convertMov = intermediate == "mov";
        await EnsureEngineAvailableAsync(convertMov, cancellationToken);
        await Task.Run(() => ValidateDownloadDirectory(downloadDir), cancellationToken);
        downloadDir = Path.GetFullPath(downloadDir);
        var expectedPath = GetFallbackTargetPath(downloadDir, targetExtension, titleHint);
        if (File.Exists(expectedPath) && !overwriteExistingFiles && !saveAsNewCopy)
            throw new DownloadFileConflictException(expectedPath);

        var identity = string.Join("\n", url, format, formatId, companionId, audioBitrate, options.Language, options.Subtitles, plan?.Start, plan?.End);
        using var operationDirectory = new TemporaryDownloadDirectory(downloadDir, plan, identity, cancellationToken);
        var sourceDirectory = operationDirectory.Path;
        var arguments = new List<string>
        {
            "--ignore-config", "--force-ipv4", "--no-playlist", "--playlist-items", "1",
            "--socket-timeout", "30", "--retries", "3", "--fragment-retries", "3",
            "--ffmpeg-location", FfmpegPath, "--encoding", "UTF-8", "--windows-filenames", "--trim-filenames", "180"
        };
        arguments.AddRange(options.ExtraArguments(isAudioOnly && !transcode && normalizedAudioFormat == "mp3", !isAudioOnly && !sidecar && !clip));
        var separateTracks = !sidecar && !isAudioOnly && !string.IsNullOrEmpty(companionId);
        var selector = companionId is null ? options.Selector(formatId, isAudioOnly, convertMov)
            : separateTracks ? $"{formatId},{companionId}" : formatId;
        if (!sidecar) arguments.AddRange(new[] { "-f", selector });
        if (format == "JPG")
            arguments.AddRange(new[] { "--skip-download", "--write-thumbnail", "--convert-thumbnails", "jpg" });
        else if (format == "SRT")
            arguments.AddRange(new[] { "--skip-download", "--write-subs", "--write-auto-subs", "--sub-langs",
                options.Subtitles.Length == 0 ? "pt-BR,pt" : options.Subtitles, "--sub-format", "srt/vtt/best", "--convert-subs", "srt" });
        else if (isAudioOnly)
        {
            // Keep the original stream when FFmpeg still needs to trim or encode it.
            if (!transcode)
            {
                arguments.AddRange(new[] { "--extract-audio", "--audio-format", normalizedAudioFormat });
                if (normalizedAudioFormat == "mp3") arguments.AddRange(new[] { "--audio-quality", audioBitrate + "K" });
            }
        }
        else if (convertMov || separateTracks)
        {
            arguments.AddRange(new[] { "--fixup", "never" });
        }
        else
        {
            arguments.AddRange(new[] { "--merge-output-format", intermediate, "--remux-video", intermediate });
        }
        arguments.AddRange(new[]
        {
            "--no-simulate", "--progress", "--newline", "--progress-delta", "0.2",
            "--print", $"post_process:{PostProcessingMarker}%(id)s",
            "--print", $"after_move:{FinalPathMarker}%(filepath)s",
            "-o", Path.Combine(sourceDirectory, convertMov || separateTracks ? "media.f%(format_id)s.%(ext)s" : "media.%(ext)s")
        });
        using var session = new YouTubeSession(url, SettingsService.LoadSettings().YouTubeCookiesPath);
        var analysis = _analysis.Take(url, DateTimeOffset.UtcNow);
        if (session.HasCookies) analysis = null;
        var downloadedPaths = new List<string>();
        string? finalPath;
        var refreshed = false;
        var reconnects = 0;
        while (true)
        {
            await Transfers.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var pause = Transfers.Interrupt;
            downloadedPaths.Clear();
            try
            {
                finalPath = await RunTransferAsync();
                break;
            }
            catch (Exception ex) when (pause.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                && ex is IOException or InvalidOperationException or OperationCanceledException)
            {
                progress?.Report(new DownloadProgressInfo { Status = "Pausado. Retome para continuar." });
            }
            catch (InvalidOperationException ex) when (analysis != null && !refreshed &&
                (ex.Message.Contains("403") || ex.Message.Contains("410") || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase)))
            {
                refreshed = true;
                analysis = null;
                progress?.Report(new DownloadProgressInfo { Status = "Renovando o link da mídia…" });
            }

            catch (InvalidOperationException ex) when (MediaTools.IsTransient(ex.Message))
            {
                if (++reconnects > 3)
                {
                    operationDirectory.Keep = plan != null;
                    throw;
                }
                analysis = null;
                progress?.Report(new DownloadProgressInfo { Status = $"Reconectando… tentativa {reconnects} de 3" });
                await Task.Delay(TimeSpan.FromSeconds(1 << reconnects), cancellationToken);
            }

            async Task<string?> RunTransferAsync()
            {
                var startInfo = CreateProcessStartInfo(session, arguments);
                if (analysis is null)
                {
                    startInfo.ArgumentList.Add("--");
                    startInfo.ArgumentList.Add(url);
                }
                else
                {
                    startInfo.ArgumentList.Add("--load-info-json");
                    startInfo.ArgumentList.Add("-");
                    startInfo.RedirectStandardInput = true;
                    startInfo.StandardInputEncoding = new UTF8Encoding(false);
                }
                using var process = new Process { StartInfo = startInfo };
                cancellationToken.ThrowIfCancellationRequested();
                process.Start();
                using var registration = cancellationToken.Register(() => TerminateProcess(process));

                var postProcessing = false;
                using var interruption = pause.Register(() =>
                {
                    if (!postProcessing) TerminateProcess(process);
                });

                string? detectedPath = null;

                string? authoritativePath = null;
                var errorOutput = new StringBuilder();
                string? lastError = null;
                async Task ReadProgressAsync(StreamReader reader, bool isErrorStream)
                {
                    string? line;
                    var currentStatus = "Iniciando download...";
                    while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
                    {
                        if (line.StartsWith(PostProcessingMarker, StringComparison.Ordinal))
                        {
                            postProcessing = true;
                            progress?.Report(new DownloadProgressInfo { Percentage = 100, Status = "Finalizando arquivo…", Speed = string.Empty, Eta = string.Empty });
                            continue;
                        }
                        if (line.StartsWith(FinalPathMarker, StringComparison.Ordinal))
                        {
                            authoritativePath = NormalizePath(line[FinalPathMarker.Length..]);
                            postProcessing = false;
                            if (convertMov || separateTracks)
                            {
                                lock (downloadedPaths) downloadedPaths.Add(authoritativePath);
                            }
                            continue;
                        }
                        if (isErrorStream && !line.StartsWith("[download]", StringComparison.Ordinal))
                        {
                            if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
                                lastError = line[6..].Trim();
                            errorOutput.AppendLine(line);
                            if (errorOutput.Length > 8192) errorOutput.Remove(0, errorOutput.Length - 8192);
                        }
                        var detailedMatch = ProgressDetailedRegex().Match(line);
                        if (detailedMatch.Success && double.TryParse(detailedMatch.Groups["percent"].Value, System.Globalization.CultureInfo.InvariantCulture, out double p1))
                        {
                            currentStatus = "Download em andamento";
                            string speed = ConvertSpeedToDecimalPrefix(detailedMatch.Groups["speed"].Value.Trim());
                            string eta = detailedMatch.Groups["eta"].Value.Trim();

                            if (eta.Contains('('))
                            {
                                eta = eta.Split('(')[0].Trim();
                            }

                            progress?.Report(new DownloadProgressInfo
                            {
                                Percentage = p1,
                                Speed = speed,
                                Eta = eta,
                                Status = currentStatus
                            });
                        }
                        else
                        {
                            var simpleMatch = ProgressSimpleRegex().Match(line);
                            if (simpleMatch.Success && double.TryParse(simpleMatch.Groups["percent"].Value, System.Globalization.CultureInfo.InvariantCulture, out double p2))
                            {
                                currentStatus = "Download em andamento";
                                progress?.Report(new DownloadProgressInfo
                                {
                                    Percentage = p2,
                                    Speed = string.Empty,
                                    Eta = string.Empty,
                                    Status = currentStatus
                                });
                            }
                            else if (line.Contains("[ExtractAudio]") || line.Contains("Extracting audio"))
                            {
                                currentStatus = $"Convertendo para {normalizedAudioFormat.ToUpperInvariant()}";
                                progress?.Report(new DownloadProgressInfo { Percentage = 100, Speed = string.Empty, Eta = string.Empty, Status = currentStatus });
                            }
                            else if (line.Contains("[VideoConvertor] Converting video from"))
                            {
                                string ext = string.IsNullOrEmpty(videoExt) ? "MP4" : videoExt.ToUpper();
                                currentStatus = $"Convertendo para {ext}";
                                progress?.Report(new DownloadProgressInfo { Percentage = 100, Speed = string.Empty, Eta = string.Empty, Status = currentStatus });
                            }
                            else if (line.Contains("[Merger] Merging formats into"))
                            {
                                currentStatus = "Mesclando arquivos...";
                                progress?.Report(new DownloadProgressInfo { Percentage = 100, Speed = string.Empty, Eta = string.Empty, Status = currentStatus });
                            }
                        }

                        var destMatch = DestinationRegex().Match(line);
                        if (destMatch.Success)
                        {
                            detectedPath = NormalizePath(destMatch.Groups["path"].Value);
                        }

                        var mergerMatch = MergerRegex().Match(line);
                        if (mergerMatch.Success)
                        {
                            detectedPath = NormalizePath(mergerMatch.Groups["path"].Value);
                        }
                    }
                }

                var readOutputTask = ReadProgressAsync(process.StandardOutput, false);
                var readErrorTask = ReadProgressAsync(process.StandardError, true);
                try
                {
                    if (analysis is not null)
                    {
                        await using var input = process.StandardInput;
                        await input.WriteAsync(analysis.AsMemory(), cancellationToken);
                    }
                    await Task.WhenAll(readOutputTask, readErrorTask, process.WaitForExitAsync(cancellationToken));
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch
                {
                    await StopProcessAsync(process);
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }
                if (process.ExitCode != 0)
                {
                    var errorMessage = !string.IsNullOrWhiteSpace(lastError) ? lastError : errorOutput.Length == 0
                        ? $"O processo de download terminou com código {process.ExitCode}."
                        : $"Erro (Code {process.ExitCode}): {errorOutput.ToString().Trim()}";
                    throw new InvalidOperationException(session.FormatError(errorMessage));
                }
                return authoritativePath ?? detectedPath;
            }
        }

        string PublishSubtitles(string media)
        {
            if (clip || isAudioOnly || options.Subtitles.Length == 0 || !Directory.Exists(sourceDirectory)) return media;
            try
            {
                // yt-dlp may emit the same language once for each selected stream.
                var subtitle = Directory.EnumerateFiles(sourceDirectory, "*.srt")
                    .FirstOrDefault(path => new FileInfo(path).Length > 0);
                if (subtitle != null)
                {
                    var destination = Path.ChangeExtension(media, options.Subtitles + ".srt");
                    NonOverwritingFilePublisher.Move(subtitle, destination, createAlternative: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                operationDirectory.Keep = true;
                AppLogger.LogWarning("Could not move subtitles. The working folder was preserved.");
            }
            return media;
        }

        if (sidecar)
        {
            var output = Directory.EnumerateFiles(sourceDirectory, "*." + targetExtension)
                .Where(file => new FileInfo(file).Length > 0).OrderBy(file => file, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidDataException(format == "SRT" ? "Nenhuma legenda no idioma escolhido. Confira Opções." : "Capa indisponível.");
            return NonOverwritingFilePublisher.Move(output, expectedPath, saveAsNewCopy);
        }
        if (separateTracks)
        {
            var files = DownloadOutputResolver.GetProducedFiles(downloadedPaths, sourceDirectory);
            if (files.Count != 2)
            {
                operationDirectory.Keep = true;
                throw new InvalidDataException($"Faltou uma das faixas. Arquivos preservados em {sourceDirectory}");
            }
            try
            {
                if (convertMov)
                {
                    var result = await ConvertMovInputsAsync(new MovInputs(files[0], files[1], false), downloadedPaths,
                        sourceDirectory, downloadDir, titleHint, overwriteExistingFiles, saveAsNewCopy, progress, cancellationToken);
                    return PublishSubtitles(result);
                }
                finalPath = Path.Combine(sourceDirectory, $"merged-{Guid.NewGuid():N}.{intermediate}");
                progress?.Report(new DownloadProgressInfo { Status = "Combinando vídeo e áudio…", Percentage = 99 });
                await MediaTrackMuxer.CombineAsync(FfmpegPath, files[0], files[1], finalPath, cancellationToken);
            }
            catch (IOException) when (convertMov && !saveAsNewCopy && !overwriteExistingFiles && File.Exists(expectedPath))
            {
                throw new DownloadFileConflictException(expectedPath);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                operationDirectory.Keep = true;
                throw new InvalidOperationException($"Falha ao combinar as faixas. Arquivos preservados em {sourceDirectory}", ex);
            }
        }
        else if (convertMov)
        {
            try
            {
                var inputs = await ResolveMovInputsAsync(downloadedPaths, sourceDirectory, cancellationToken);
                var output = await ConvertMovInputsAsync(inputs, downloadedPaths, sourceDirectory, downloadDir,
                    titleHint, overwriteExistingFiles, saveAsNewCopy, progress, cancellationToken);
                return PublishSubtitles(output);
            }
            catch (IOException) when (!overwriteExistingFiles && !saveAsNewCopy && File.Exists(expectedPath))
            {
                throw new DownloadFileConflictException(expectedPath);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                operationDirectory.Keep = true;
                throw new InvalidOperationException($"Falha na conversão. Arquivos preservados em {sourceDirectory}", ex);
            }
        }

        var resolvedPath = isAudioOnly && transcode
            ? DownloadOutputResolver.GetProducedFiles(new[] { finalPath ?? "" }, sourceDirectory)
                .SingleOrDefault(path => Path.GetFileName(path).StartsWith("media.", StringComparison.OrdinalIgnoreCase))
            : DownloadOutputResolver.ResolveSingleFile(finalPath, sourceDirectory, intermediate);
        if (resolvedPath is null)
            throw new FileNotFoundException("Não foi possível localizar um arquivo completo produzido por esta operação de download.", sourceDirectory);

        var targetPath = expectedPath;
        if (transcode)
        {
            progress?.Report(new DownloadProgressInfo { Percentage = 99, Status = clip ? "Recortando trecho…" : $"Convertendo para {format}…" });
            var converted = await MediaTools.ConvertAsync(FfmpegPath, resolvedPath, targetPath, plan?.Start ?? 0, plan?.End,
                options.Hardware, cancellationToken, saveAsNewCopy, audioBitrate);
            return PublishSubtitles(converted);
        }
        if (overwriteExistingFiles)
        {
            File.Move(resolvedPath, targetPath, overwrite: true);
            return PublishSubtitles(targetPath);
        }

        try
        {
            return PublishSubtitles(NonOverwritingFilePublisher.Move(resolvedPath, targetPath, saveAsNewCopy));
        }
        catch (IOException) when (!saveAsNewCopy && File.Exists(targetPath))
        {
            throw new DownloadFileConflictException(targetPath);
        }
    }
}
