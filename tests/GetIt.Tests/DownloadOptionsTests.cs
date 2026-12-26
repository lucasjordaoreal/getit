using System.Text.Json;
using GetIt_App.Services;
using Xunit;

namespace GetIt.Tests;

public class DownloadOptionsTests
{
    [Theory]
    [InlineData(0, 2160)]
    [InlineData(1440, 1080)]
    [InlineData(1080, 1080)]
    [InlineData(360, 720)]
    public void SelectsHighestAvailableAtOrBelowPreference(int limit, int expected) =>
        Assert.Equal(expected, DownloadOptions.ChooseHeight([1080, 2160, 720], limit));

    [Fact]
    public void MalformedSettingsCannotAddYtDlpOptions()
    {
        var options = new DownloadOptions
        {
            Parallelism = 100,
            LimitKib = -1,
            Height = -2,
            Bitrate = "0",
            Language = "en]/worst",
            Subtitles = "--exec",
            Format = "xyz"
        };
        options.Normalize();
        Assert.Equal(4, options.Parallelism);
        Assert.Equal(0, options.Height);
        Assert.Equal("MP4", options.Format);
        Assert.Equal("320", options.Bitrate);
        Assert.DoesNotContain("worst", options.Selector("137", false, false));
        Assert.DoesNotContain("--sub-langs", options.ExtraArguments(false, true));
        Assert.DoesNotContain("--limit-rate", options.ExtraArguments(false, true));
    }

    [Fact]
    public void VideoAndMp3UseTheRightProcessingOptions()
    {
        var options = new DownloadOptions { Language = "pt-BR", Subtitles = "es", LimitKib = 512 };
        Assert.StartsWith("137+(bestaudio[language^=pt-BR]", options.Selector("137", false, false));
        Assert.EndsWith("/137", options.Selector("137", false, false));
        var mp3 = options.ExtraArguments(true, false).ToArray();
        Assert.Contains("--embed-metadata", mp3);
        Assert.Contains("--embed-thumbnail", mp3);
        Assert.DoesNotContain("--write-subs", mp3);
        var video = options.ExtraArguments(false, true).ToArray();
        Assert.Contains("--continue", video);
        Assert.Contains("512K", video);
        Assert.Contains("srt", video);
        Assert.Contains("es", video);
        Assert.DoesNotContain("--embed-thumbnail", video);
    }

    [Fact]
    public void CanonicalYouTubeKeysPreserveCaseAndIgnoreTracking()
    {
        string[] links = ["https://youtu.be/BaW_jenozKc", "https://www.youtube.com/watch?v=BaW_jenozKc&si=share",
            "https://youtube.com/shorts/BaW_jenozKc", "https://youtube.com/watch?v=baw_jenozkc"];
        var preview = BatchUrlPolicy.CreatePreview(string.Join('\n', links), []);
        Assert.Equal(2, preview.ReadyCount);
        Assert.Equal(2, preview.DuplicateInBatchCount);
        Assert.Equal(1, BatchUrlPolicy.CreatePreview(links[1], [links[0]]).AlreadyInQueueCount);
        Assert.Equal(1, BatchUrlPolicy.CreatePreview("https://example.org/" + new string('a', 4096), []).InvalidCount);
    }

    [Fact]
    public void FullBatchOfSmallAnalysesCanBeReusedOnce()
    {
        var cache = new YouTubeAnalysisCache();
        var now = DateTimeOffset.UtcNow;
        const string json = """{"extractor":"youtube","live_status":"not_live","formats":[{}]}""";
        using var info = JsonDocument.Parse(json);
        var urls = Enumerable.Range(1, 50).Select(i => $"https://youtu.be/{i:D11}").ToArray();
        foreach (var url in urls) cache.Remember(url, info.RootElement, json, now);
        foreach (var url in urls) Assert.Equal(json, cache.Take(url, now.AddSeconds(1)));
    }

    [Fact]
    public void MissingFileLetsPublicVideosContinueWithoutCookies()
    {
        using var session = new YouTubeSession("https://youtu.be/BaW_jenozKc", Path.GetRandomFileName());
        Assert.True(session.Unavailable);
        Assert.False(session.HasCookies);
        Assert.Contains("Atualize-o", session.FormatError("login required"));
    }

    [Fact]
    public async Task PauseInterruptsActiveWorkersAndAllowsCancellationWhilePaused()
    {
        var gate = new TransferGate();
        var active = gate.Interrupt;
        gate.Pause();
        Assert.True(active.IsCancellationRequested);
        using var cancel = new CancellationTokenSource();
        var first = gate.WaitAsync(cancel.Token);
        var second = gate.WaitAsync(CancellationToken.None);
        Assert.False(first.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        gate.Resume();
        await second;
        Assert.False(gate.Interrupt.IsCancellationRequested);
    }

    [Fact]
    public async Task ValidationIsSharedUntilTheBinaryChanges()
    {
        var cache = new EngineValidationCache();
        var path = Path.GetTempFileName();
        var calls = 0;
        async Task<IReadOnlyList<DownloadEngineIssue>> Validate(CancellationToken token)
        {
            calls++;
            await Task.Yield();
            return File.Exists(path) ? [] : [new("test", path, "missing")];
        }
        Task<IReadOnlyList<DownloadEngineIssue>> Check() => cache.CheckAsync([path], Validate, CancellationToken.None);
        try
        {
            await Task.WhenAll(Check(), Check(), Check());
            Assert.Equal(1, calls);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
            await Check();
            Assert.Equal(2, calls);
        }
        finally { File.Delete(path); }
        Assert.Single(await Check());
        Assert.Single(await Check());
        Assert.Equal(4, calls);
    }
}
