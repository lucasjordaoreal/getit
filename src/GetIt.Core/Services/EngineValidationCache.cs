namespace GetIt_App.Services;

public sealed class EngineValidationCache
{
    private readonly SemaphoreSlim _lock = new(1);
    private string? _key;
    private long _checked;

    public async Task<IReadOnlyList<DownloadEngineIssue>> CheckAsync(string[] paths,
        Func<CancellationToken, Task<IReadOnlyList<DownloadEngineIssue>>> validate, CancellationToken token)
    {
        await _lock.WaitAsync(token);
        try
        {
            var key = string.Join('|', paths.Select(path => path + ":" + File.GetLastWriteTimeUtc(path).Ticks));
            if (_key == key && Environment.TickCount64 - _checked < 120000 && paths.All(File.Exists))
                return [];
            _key = null;
            var result = await validate(token);
            if (result.Count == 0)
            {
                _key = key;
                _checked = Environment.TickCount64;
            }
            return result;
        }
        finally { _lock.Release(); }
    }
}
