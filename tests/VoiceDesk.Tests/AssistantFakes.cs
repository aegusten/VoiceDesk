using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace VoiceDesk.Tests;

// More stand-ins, only for the tests of the assistant loop.

/// <summary>A FakeOperator that also lets a test step in before each look at the screen.</summary>
internal sealed class WatchedOperator : IOperator
{
    private readonly FakeOperator _inner;

    public WatchedOperator(FakeOperator inner) => _inner = inner;

    /// <summary>Runs before each look, with the number of that look (from 1).</summary>
    public Action<int>? BeforeLook;

    /// <summary>Runs before the keys and buttons are let go.</summary>
    public Action? BeforeLetGo;

    public ActionResult Do(string action, IReadOnlyDictionary<string, JsonElement> input, CancellationToken stop) =>
        _inner.Do(action, input, stop);

    public Picture Look(CancellationToken stop)
    {
        BeforeLook?.Invoke(_inner.Looks + 1);
        return _inner.Look(stop);
    }

    public bool Changed => _inner.Changed;

    public void LetGo()
    {
        BeforeLetGo?.Invoke();
        _inner.LetGo();
    }
}

/// <summary>A guard that lets a test watch or hold up the wait for a still person.</summary>
internal sealed class WatchedGuard : IGuard
{
    public bool PersonActive { get; set; }
    public string? Private;

    /// <summary>Runs when the assistant waits for the person to be still. Without it they are still at once.</summary>
    public Func<int, CancellationToken, Task>? OnWait;

    public void Arm() => PersonActive = false;

    public async Task WaitStillAsync(int quietMs, CancellationToken stop)
    {
        if (OnWait != null) await OnWait(quietMs, stop);
        PersonActive = false;
    }

    public string? PrivateWindow() => Private;
}

/// <summary>A brain whose turn still arrives although it was told to stop: the reply was already on its way.</summary>
internal sealed class LateBrain : IBrain
{
    public Queue<BrainTurn> Turns { get; } = new();
    public List<BrainInput> Got { get; } = new();

    /// <summary>Runs when the brain is asked, before it answers.</summary>
    public Action<BrainInput>? OnAsk;

    public Task<BrainTurn> NextAsync(BrainInput input, CancellationToken stop)
    {
        Got.Add(input);
        OnAsk?.Invoke(input);
        return Task.FromResult(Turns.Count > 0 ? Turns.Dequeue() : FakeBrain.Says("Done."));
    }

    public void Forget()
    {
    }
}

/// <summary>A voice that keeps the order of what it was told, and lets a test step in while a sentence starts.</summary>
internal sealed class WatchedVoice : IVoice
{
    public List<string> Log { get; } = new();

    /// <summary>Runs when a sentence is given, before it counts as spoken.</summary>
    public Action<string>? OnSay;

    public void Say(string text)
    {
        OnSay?.Invoke(text);
        Log.Add($"say {text}");
    }

    public void Hush() => Log.Add("hush");
}

/// <summary>
/// A thread with a queue of work of its own, like the thread of the bar: what is awaited on it comes
/// back to it, and while one piece of work keeps it busy it can do nothing else.
/// </summary>
internal sealed class OneThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> _queue = new();

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    /// <summary>Starts the work on the calling thread and runs what comes back to it, until the work is done.</summary>
    public void Run(Func<Task> work, TimeSpan patience)
    {
        SynchronizationContext? before = Current;
        SetSynchronizationContext(this);
        try
        {
            Task task = work();
            var waited = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (waited.Elapsed > patience) Assert.Fail($"Still not done after {patience.TotalSeconds:0} seconds.");
                if (_queue.TryTake(out var next, 20)) next.Work(next.State);
            }
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(before);
        }
    }
}
