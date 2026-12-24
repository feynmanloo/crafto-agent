namespace AvaloniaAssistant.UI.Services;

/// <summary>Periodic work owned by the UI thread; stopping invalidates already posted ticks.</summary>
internal sealed class UiTimer
{
    private Timer? _timer;
    private int _generation;
    private int _queued;

    public required TimeSpan Interval { get; init; }
    public event EventHandler? Tick;

    public void Start()
    {
        if (_timer is not null)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _generation);
        _timer = new Timer(_ =>
        {
            if (generation != Volatile.Read(ref _generation) || Interlocked.Exchange(ref _queued, 1) != 0)
            {
                return;
            }

            Ui.Post(() =>
            {
                Interlocked.Exchange(ref _queued, 0);
                if (generation == Volatile.Read(ref _generation))
                {
                    Tick?.Invoke(this, EventArgs.Empty);
                }
            });
        }, null, Interval, Interval);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _generation);
        _timer?.Dispose();
        _timer = null;
    }
}
