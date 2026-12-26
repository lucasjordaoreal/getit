using System.Diagnostics;

namespace GetIt_App.Services;

public static class MediaTrackMuxer
{
    public static async Task CombineAsync(string ffmpeg, string video, string audio, string output, CancellationToken token)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-n", "-v", "error", "-i", video, "-i", audio,
            "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
            "-movflags", "+faststart", output })
            info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException("Não foi possível iniciar o FFmpeg.");
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var details = await error;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || !File.Exists(output))
            throw new InvalidDataException($"Falha do FFmpeg ao combinar as faixas. {details.Trim()}");
    }
}
