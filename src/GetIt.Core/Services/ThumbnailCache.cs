using System.Security.Cryptography;
using System.Text;

namespace GetIt_App.Services;

public static class ThumbnailCache
{
    private static readonly SemaphoreSlim Slots = new(4);
    private static readonly string Root = Path.Combine(AppInfo.AppDataDirectory, "Thumbnails");
    private static int _writes;

    public static async Task<byte[]> GetAsync(HttpClient client, Uri source, CancellationToken token)
    {
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(Root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.AbsoluteUri))) + ".thumb");
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length is > 0 and <= 4194304 && file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-7))
                    return await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var bytes = await client.GetByteArrayAsync(source, token).ConfigureAwait(false);
            try
            {
                if (bytes.Length is > 0 and <= 4194304)
                {
                    Directory.CreateDirectory(Root);
                    var temp = path + Guid.NewGuid().ToString("N");
                    try
                    {
                        await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
                        File.Move(temp, path, true);
                    }
                    finally { File.Delete(temp); }
                    if (Interlocked.Increment(ref _writes) % 10 == 1)
                    {
                        long used = 0;
                        foreach (var item in new DirectoryInfo(Root).EnumerateFiles("*.thumb").OrderByDescending(i => i.LastWriteTimeUtc))
                            if ((used += item.Length) > 64L * 1024 * 1024 || item.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)) item.Delete();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return bytes;
        }
        finally { Slots.Release(); }
    }
}
