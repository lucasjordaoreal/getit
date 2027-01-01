using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GetIt_App.ViewModels;

namespace GetIt_App.Services;

public sealed class DownloadQueueService
{
    private CancellationTokenSource? _globalCts;
    private TaskCompletionSource _changed = NewSignal();
    private readonly HashSet<DownloadItemViewModel> _attempted = [];
    private HashSet<DownloadItemViewModel>? _scope;
    private readonly HashSet<DownloadItemViewModel> _copies = [];
    public bool Paused { get; private set; }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Refresh()
    {
        var signal = _changed;
        _changed = NewSignal();
        signal.TrySetResult();
    }

    public void SetPaused(bool paused)
    {
        Paused = paused;
        Refresh();
    }

    public void Request(DownloadItemViewModel item, bool copy = false)
    {
        _scope?.Add(item);
        _attempted.Remove(item);
        if (copy) _copies.Add(item);
        Refresh();
    }

    // Only the UI dispatcher mutates the queue. Re-read it at each available slot
    // so edits, in-flight metadata requests and additions do not invalidate an enumerator.
    public async Task DownloadAllAsync(IList<DownloadItemViewModel> queue, string destinationFolder,
        int parallelism, IEnumerable<DownloadItemViewModel>? selection = null, DownloadItemViewModel? copy = null)
    {
        if (_globalCts != null) return;
        using var lifetime = new CancellationTokenSource();
        _globalCts = lifetime;
        _scope = selection?.ToHashSet();
        if (copy != null) _copies.Add(copy);
        var active = new Dictionary<DownloadItemViewModel, Task>();
        bool Pending(DownloadItemViewModel item) =>
            (_scope == null || _scope.Contains(item)) && !_attempted.Contains(item)
            && !item.IsDownloadComplete && !item.IsHeld && !item.SkipRun;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                foreach (var item in active.Keys.ToArray())
                {
                    if (!active[item].IsCompleted) continue;
                    await active[item];
                    active.Remove(item);
                }
                while (!Paused && active.Count < Math.Clamp(parallelism, 1, 4) && !lifetime.IsCancellationRequested)
                {
                    var next = queue.FirstOrDefault(item => Pending(item) && item.HasMetadata &&
                        !item.IsFetching && !item.IsDownloading && !active.ContainsKey(item));
                    if (next is null) break;
                    _attempted.Add(next);
                    active.Add(next, next.StartDownloadAsync(destinationFolder, lifetime.Token, _copies.Remove(next)));
                }
                if (active.Count == 0 && !queue.Any(item => Pending(item) && (item.IsFetching || item.HasMetadata))) break;
                await Task.WhenAny(active.Values.Append(_changed.Task));
            }
            await Task.WhenAll(active.Values);
        }
        finally
        {
            _globalCts = null;
            _scope = null;
            _copies.Clear();
            _attempted.Clear();
            Paused = false;
        }
    }

    public void CancelAll(IList<DownloadItemViewModel> queue)
    {
        _globalCts?.Cancel();
        Refresh();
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
