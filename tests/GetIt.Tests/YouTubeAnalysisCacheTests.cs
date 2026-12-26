using System.Text.Json;
using GetIt_App.Services;
using Xunit;

namespace GetIt.Tests;

public sealed class YouTubeAnalysisCacheTests
{
    private const string Video = "https://www.youtube.com/watch?v=example";
    private const string Analysis = """{"extractor":"youtube","live_status":"not_live","formats":[{"format_id":"137"}]}""";

    [Fact]
    public void ReusesOnlyTheExactUrlOnce()
    {
        var cache = new YouTubeAnalysisCache();
        var now = DateTimeOffset.UtcNow;
        using var info = JsonDocument.Parse(Analysis);
        cache.Remember(Video, info.RootElement, Analysis, now);
        Assert.Null(cache.Take(Video + "2", now));
        Assert.Equal(Analysis, cache.Take(Video, now.AddMinutes(1)));
        Assert.Null(cache.Take(Video, now.AddMinutes(2)));
    }

    [Theory]
    [InlineData(Video, "not_live", 5)]
    [InlineData(Video, "is_live", 0)]
    [InlineData(Video, "is_upcoming", 0)]
    [InlineData("https://example.org/watch?v=example", "not_live", 0)]
    public void FallsBackToUrlForStaleLiveOrUnrelatedMedia(string url, string status, int minutes)
    {
        var cache = new YouTubeAnalysisCache();
        var now = DateTimeOffset.UtcNow;
        var json = Analysis.Replace("not_live", status);
        using var info = JsonDocument.Parse(json);
        cache.Remember(url, info.RootElement, json, now);
        Assert.Null(cache.Take(url, now.AddMinutes(minutes)));
    }
}
