using GetIt_App.Services;
using Xunit;

namespace GetIt.Tests;

public sealed class YouTubeSessionTests
{
    private const string Video = "https://www.youtube.com/watch?v=example";
    private const string LoginError = "ERROR: [youtube] Sign in to confirm you’re not a bot. Use --cookies-from-browser or --cookies";
    private const string Header = "# Netscape HTTP Cookie File\n";
    private const string Row = ".youtube.com\tTRUE\t/\tTRUE\t0\tTEST\tfake-value";

    [Fact]
    public void AnonymousByDefaultAndExplainsLoginChallenge()
    {
        using var session = new YouTubeSession(Video, new AppSettings().YouTubeCookiesPath);
        var arguments = new List<string>();
        session.AddArguments(arguments);
        Assert.Empty(arguments);
        Assert.Contains("Configurações > Cookies do YouTube", session.FormatError(LoginError));
        Assert.Equal("HTTP Error 403", session.FormatError("HTTP Error 403"));
    }

    [Theory]
    [InlineData("https://youtube.com.example.org/watch?v=test")]
    [InlineData("https://notyoutube.com")]
    [InlineData("https://youtube.com@example.org")]
    [InlineData("file://youtube.com/video")]
    public void UnrelatedUrlsNeverOpenConfiguredFile(string url)
    {
        using var session = new YouTubeSession(url, "missing.txt");
        Assert.False(session.HasCookies);
        Assert.Equal(LoginError, session.FormatError(LoginError));
    }

    [Fact]
    public void ParallelOperationsUseSeparateFilteredJarsAndLeaveSourceUnchanged()
    {
        var source = Path.GetTempFileName();
        try
        {
            var original = Header + "#HttpOnly_" + Row + "\n" +
                ".example.org\tTRUE\t/\tTRUE\t0\tOTHER\tunrelated\n" +
                ".youtube.com\tTRUE\t/\tTRUE\t1\tOLD\texpired\n";
            File.WriteAllText(source, original);
            var arguments = new List<string>();
            using (var first = new YouTubeSession("https://youtu.be/example", source))
            using (var second = new YouTubeSession("https://music.youtube.com/playlist?list=example", source))
            {
                first.AddArguments(arguments);
                second.AddArguments(arguments);
                Assert.Equal("--cookies", arguments[0]);
                Assert.Equal("--cookies", arguments[2]);
                Assert.NotEqual(source, arguments[1]);
                Assert.NotEqual(arguments[1], arguments[3]);
                File.WriteAllText(arguments[1], "updated by yt-dlp");
                Assert.Equal([Header.TrimEnd(), Row], File.ReadAllLines(arguments[3]));
                Assert.Contains("atualize o arquivo", first.FormatError(LoginError));
            }
            Assert.False(File.Exists(arguments[1]));
            Assert.False(File.Exists(arguments[3]));
            Assert.Equal(original, File.ReadAllText(source));
        }
        finally { File.Delete(source); }
    }

    [Theory]
    [InlineData(Row)]
    [InlineData(Header + "not a cookie")]
    [InlineData(Header + ".notyoutube.com\tTRUE\t/\tTRUE\t0\tTEST\tfake-value")]
    [InlineData(Header + ".youtube.com\tTRUE\t/\tTRUE\t1\tTEST\tfake-value")]
    public void InvalidFilesDoNotExposeContents(string contents)
    {
        var source = Path.GetTempFileName();
        try
        {
            File.WriteAllText(source, contents);
            var error = Assert.Throws<InvalidDataException>(() => YouTubeSession.Validate(source));
            Assert.DoesNotContain("fake-value", error.ToString());
            Assert.DoesNotContain(source, error.ToString());
        }
        finally { File.Delete(source); }
    }
}
