using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GetIt_App.ViewModels;

namespace GetIt_App.Services;

public sealed class DownloadQueueService
{
    private readonly SemaphoreSlim _downloadAllLock = new(1, 1);
    private CancellationTokenSource? _globalCts;

    public async Task DownloadAllAsync(IList<DownloadItemViewModel> queue, string destinationFolder)
    {
        if (queue.Count == 0)
        {
            return;
        }

        await _downloadAllLock.WaitAsync();
        try
        {
            if (queue.All(item => !item.HasMetadata || item.IsDownloadComplete || item.IsDownloading))
            {
                return;
            }

            foreach (var item in queue)
            {
                item.IsQueueLocked = true;
            }

            _globalCts?.Cancel();
            _globalCts?.Dispose();
            _globalCts = new CancellationTokenSource();

            try
            {
                var token = _globalCts.Token;
                var pending = new Queue<DownloadItemViewModel>(queue.Where(
                    item => item.HasMetadata && !item.IsDownloadComplete && !item.IsDownloading));
                var workers = Math.Min(pending.Count, SettingsService.LoadSettings().Downloads.Parallelism);
                // Keep all collection and property updates on the UI dispatcher.
                async Task WorkerAsync()
                {
                    while (!token.IsCancellationRequested && pending.TryDequeue(out var item))
                        await item.StartDownloadAsync(destinationFolder, token);
                }
                await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => WorkerAsync()));
            }
            finally
            {
                foreach (var item in queue)
                {
                    item.IsQueueLocked = false;
                }

                _globalCts?.Cancel();
                _globalCts?.Dispose();
                _globalCts = null;
            }
        }
        finally
        {
            _downloadAllLock.Release();
        }
    }

    public async Task RetryItemAsync(IList<DownloadItemViewModel> queue, DownloadItemViewModel item,
        string destinationFolder, bool saveAsNewCopy)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(item);
        await _downloadAllLock.WaitAsync();
        try
        {
            if (!queue.Contains(item) || !item.CanRetryDownload)
                return;

            foreach (var queuedItem in queue)
            {
                queuedItem.IsQueueLocked = true;
            }

            _globalCts?.Cancel();
            _globalCts?.Dispose();
            _globalCts = new CancellationTokenSource();
            try
            {
                await item.StartDownloadAsync(destinationFolder, _globalCts.Token, saveAsNewCopy);
            }
            finally
            {
                foreach (var queuedItem in queue)
                {
                    queuedItem.IsQueueLocked = false;
                }

                _globalCts?.Cancel();
                _globalCts?.Dispose();
                _globalCts = null;
            }
        }
        finally
        {
            _downloadAllLock.Release();
        }
    }

    public void CancelAll(IList<DownloadItemViewModel> queue)
    {
        _globalCts?.Cancel();
        foreach (var item in queue)
        {
            item.CancelCurrentOperation();
        }
    }

    public void ClearQueue(IList<DownloadItemViewModel> queue)
    {
        CancelAll(queue);
        queue.Clear();
    }
}
