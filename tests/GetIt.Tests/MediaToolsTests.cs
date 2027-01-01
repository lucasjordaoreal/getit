using GetIt_App.Services;
using Xunit;

namespace GetIt.Tests;

public sealed class MediaToolsTests
{
    [Theory]
    [InlineData("1:02:03", 3723d)]
    [InlineData("90:05", 5405d)]
    [InlineData(" 70 ", 70d)]
    [InlineData("01:60", null)]
    [InlineData("7:2:60", null)]
    [InlineData("-5", null)]
    [InlineData("1:2:3:4", null)]
    [InlineData("864000", null)]
    public void ParsesTrimBoundaries(string value, double? expected)
    {
        Assert.Equal(expected, MediaTools.Seconds(value));
        if (expected.HasValue) Assert.Equal(expected, MediaTools.Seconds(MediaTools.Clock(expected.Value)));
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("lpt1.mp3", "_lpt1.mp3")]
    [InlineData("..", "download")]
    [InlineData("a/b:c", "a_b_c")]
    [InlineData("  teste... ", "teste")]
    public void SafeWindowsNames(string input, string result) => Assert.Equal(result, MediaTools.SafeName(input));

    [Fact]
    public void FormatsNamesAndKeepsPlaylistsUnderDestination()
    {
        var formatted = MediaTools.Name("{canal} - {titulo} [{id}] ({formato})", "Um:dois", "B", "abc", "MKV");
        Assert.Equal("B - Um_dois [abc] (MKV)", formatted);
        Assert.Equal(@"D:\Pasta\Playlists\.._Lista", MediaTools.Folder(@"D:\Pasta", "MOV", @"..\Lista", true));
        Assert.Equal(@"D:\Pasta", MediaTools.Folder(@"D:\Pasta", "MOV", @"..\Lista", false));
        Assert.Equal(@"D:\Pasta\Músicas", MediaTools.Folder(@"D:\Pasta", "OPUS", "", true));
        Assert.Equal(139, MediaTools.SafeName(new string('a', 139) + "🌊").Length);
    }

    [Theory]
    [InlineData("Connection reset by peer", true)]
    [InlineData("HTTP Error 503", true)]
    [InlineData("HTTP Error 403", false)]
    [InlineData("Sign in to confirm", false)]
    public void DistinguishesNetworkAndAuthentication(string message, bool shouldRetry) =>
        Assert.Equal(shouldRetry, MediaTools.IsTransient(message));

    [Fact]
    public void NewFormatsPersistAndFallbackIsSafe()
    {
        foreach (var format in DownloadPresetPolicy.SupportedFormats)
        {
            var options = new DownloadOptions { Format = format, Hardware = false, Organize = true };
            options.Normalize();
            Assert.Equal(format, options.Format);
            Assert.True(MediaTools.Video(format) || MediaTools.Audio(format) || format is "JPG" or "SRT");
            Assert.False(options.Copy().Hardware);
            Assert.True(options.Copy().Organize);
        }
        var invalid = new DownloadOptions { Format = "../unsupported", NamePattern = "" };
        invalid.Normalize();
        Assert.Equal("MP4", invalid.Format);
        Assert.Equal("{titulo}", invalid.NamePattern);
    }
}
