namespace GetIt_App.Services;

// The queue and its download continuations run on the UI dispatcher.
public sealed class TransferGate
{
    private TaskCompletionSource? _resume;
    private CancellationTokenSource _interrupt = new();
    public bool Paused => _resume != null;
    public CancellationToken Interrupt => _interrupt.Token;

    public void Pause()
    {
        if (Paused) return;
        _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _interrupt.Cancel();
    }

    public void Resume()
    {
        if (_resume == null) return;
        _interrupt.Dispose();
        _interrupt = new();
        _resume.TrySetResult();
        _resume = null;
    }

    public Task WaitAsync(CancellationToken token) => _resume?.Task.WaitAsync(token) ?? Task.CompletedTask;
}
