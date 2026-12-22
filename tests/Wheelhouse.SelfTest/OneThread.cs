using System.Collections.Concurrent;

namespace Wheelhouse.SelfTest;

/// <summary>Runs async checks on one thread, as the app's window does: what follows an await comes back to this thread,
/// so a refresh in flight never runs at the same time as the check itself.</summary>
internal sealed class OneThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Call, object? State)> _calls = [];

    public override void Post(SendOrPostCallback d, object? state) => _calls.Add((d, state));

    public static void Run(Func<Task> checks)
    {
        var before = Current;
        var thread = new OneThread();
        SetSynchronizationContext(thread);
        try
        {
            var task = checks();
            task.ContinueWith(_ => thread._calls.Add((_ => { }, null)), TaskScheduler.Default);   // wakes the loop at the end
            while (!task.IsCompleted)
            {
                var (call, state) = thread._calls.Take();
                call(state);
            }
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(before); }
    }
}
