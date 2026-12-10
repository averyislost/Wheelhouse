namespace Wheelhouse.Presentation.Sync;

/// <summary>
/// The logic of "which iPods are plugged in": rescans through a <c>scan</c> function (the App passes
/// IpodDevice.FindAll()), compares the roots with <see cref="Current"/> and raises <see cref="Changed"/> only when they
/// differ. A Windows volume notification asks for rescans after 0.5 s, 2 s and 5 s, because a drive letter can
/// become ready late. The App's IpodWatcher adds the Windows window that hears the notifications.
/// </summary>
public sealed class IpodDriveTracker : IIpodWatcher
{
    private static readonly TimeSpan[] DefaultDelays = [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    private readonly Func<IReadOnlyList<IpodDriveSeen>> _scan;
    private readonly Action<string, Exception>? _onError;
    private readonly IReadOnlyList<TimeSpan> _delays;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly CancellationTokenSource _cts = new();
    /// <summary>Guards <see cref="_current"/>.</summary>
    private readonly object _lock = new();
    /// <summary>One scan at a time, so an older scan can't land after a newer one.</summary>
    private readonly object _scanLock = new();
    private readonly List<Task> _pending = [];
    private IReadOnlyList<IpodDriveSeen> _current = [];
    private volatile bool _disposed;

    /// <param name="scan">Lists the iPods plugged in now. May be slow and may throw; it runs on a background thread.</param>
    /// <param name="onError">Told about a scan that threw (what failed, the exception); the scan is then ignored.</param>
    /// <param name="delays">When to rescan after a volume event (default 0.5 s, 2 s, 5 s).</param>
    /// <param name="wait">Waits for a delay (tests pass one that returns at once).</param>
    public IpodDriveTracker(Func<IReadOnlyList<IpodDriveSeen>> scan, Action<string, Exception>? onError = null,
        IReadOnlyList<TimeSpan>? delays = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        _scan = scan;
        _onError = onError;
        _delays = delays ?? DefaultDelays;
        _wait = wait ?? Task.Delay;
    }

    public IReadOnlyList<IpodDriveSeen> Current
    {
        get { lock (_lock) return _current; }
    }

    public event EventHandler? Changed;

    /// <summary>The first scan, started at once in the background.</summary>
    public void Start() => _ = RescanAsync();

    /// <summary>Scans now (on a background thread). Completes once the scan and any <see cref="Changed"/> are done.</summary>
    public Task RescanAsync()
    {
        if (_disposed) return Task.CompletedTask;
        return Track(Task.Run(Rescan));
    }

    public void LookAgainSoon() => _ = VolumeEventAsync();

    /// <summary>A volume arrived or left: rescans after each delay. Completes when the last one is done.</summary>
    public Task VolumeEventAsync()
    {
        if (_disposed) return Task.CompletedTask;
        var waits = _delays.Select(d => _wait(d, _cts.Token)).ToList();
        return Track(Task.WhenAll(waits.Select(async w =>
        {
            try { await w.ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            await RescanAsync().ConfigureAwait(false);
        })));
    }

    /// <summary>Waits until no scan is running or waiting.</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_pending)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                tasks = [.. _pending];
            }
            if (tasks.Length == 0) return;
            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (Exception) { /* a failed task has nothing left to wait for */ }
        }
    }

    private Task Track(Task task)
    {
        lock (_pending)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
        return task;
    }

    private void Rescan()
    {
        bool changed;
        lock (_scanLock)
        {
            if (_disposed) return;
            IReadOnlyList<IpodDriveSeen> found;
            try
            {
                found = _scan().OrderBy(d => d.Root, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                try { _onError?.Invoke("Looking for iPods failed", e); }
                catch (Exception) { /* logging must not break scanning */ }
                return;
            }
            lock (_lock)
            {
                // Root and label: another iPod can take over a drive letter.
                changed = !found.Select(d => (d.Root.ToUpperInvariant(), d.VolumeLabel ?? ""))
                    .SequenceEqual(_current.Select(d => (d.Root.ToUpperInvariant(), d.VolumeLabel ?? "")));
                if (changed) _current = found;
            }
        }
        if (changed && !_disposed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
    }
}
