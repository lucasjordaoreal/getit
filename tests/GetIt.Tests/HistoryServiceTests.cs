using GetIt_App;
using GetIt_App.Services;
using Xunit;

namespace GetIt.Tests;

[Collection(AppDataTestCollection.Name)]
public class HistoryServiceTests
{
    [Fact]
    public async Task EditsLegacyFavoritesWithoutLosingNewerRecordsOrRemovingFiles()
    {
        var path = Path.Combine(AppInfo.AppDataDirectory, "test.mp4");
        await File.WriteAllTextAsync(path, "original");
        try
        {
            var old = new HistoryItem { Title = "Old", Url = "https://example.test/old", LocalFilePath = path };
            await HistoryService.SaveHistoryAsync([old]);
            await HistoryService.AddHistoryItemAsync(new HistoryItem { Title = "New", Url = "https://example.test/new" });
            await HistoryService.EditAsync([old], item => item.Favorite = true);
            var loaded = await HistoryService.LoadHistoryAsync();
            Assert.Equal("New", loaded[0].Title);
            Assert.True(loaded[1].Favorite);
            Assert.NotEqual(Guid.Empty, loaded[1].Id);
            await HistoryService.EditAsync(loaded, null);
            Assert.Empty(await HistoryService.LoadHistoryAsync());
            Assert.Equal("original", await File.ReadAllTextAsync(path));
        }
        finally
        {
            File.Delete(path);
            await HistoryService.ClearHistoryAsync();
        }
    }

    private static string HistoryPath => Path.Combine(AppInfo.AppDataDirectory, "history.json");

    [Fact]
    public async Task AddHistoryItemAsync_ShouldInsertNewestAtBeginning()
    {
        var original = File.Exists(HistoryPath) ? await File.ReadAllTextAsync(HistoryPath) : null;

        try
        {
            var initial = new List<HistoryItem>
            {
                new() { Title = "Primeiro", Url = "https://example.com/1", LocalFilePath = "C:/downloads/1.mp4" },
                new() { Title = "Segundo", Url = "https://example.com/2", LocalFilePath = "C:/downloads/2.mp4" }
            };

            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
            await File.WriteAllTextAsync(HistoryPath, System.Text.Json.JsonSerializer.Serialize(initial));

            await HistoryService.AddHistoryItemAsync(new HistoryItem
            {
                Title = "Mais recente",
                Url = "https://example.com/3",
                LocalFilePath = "C:/downloads/3.mp4"
            });

            var history = await HistoryService.LoadHistoryAsync();

            Assert.Equal("Mais recente", history[0].Title);
            Assert.Equal(3, history.Count);
        }
        finally
        {
            if (original is not null)
            {
                await File.WriteAllTextAsync(HistoryPath, original);
            }
            else if (File.Exists(HistoryPath))
            {
                File.Delete(HistoryPath);
            }
        }
    }
}
