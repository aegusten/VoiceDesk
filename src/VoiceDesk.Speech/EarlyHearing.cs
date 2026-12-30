using System.Runtime.CompilerServices;

namespace VoiceDesk.Speech;

/// <summary>
/// Makes the text of an utterance while it is not yet sure that the utterance is over. A short quiet starts it.
/// When the speech goes on, that text is thrown away. When the utterance ends, the text is there at once or soon.
/// Safe to call from any thread, and none of the calls of the ear waits.
/// <para>The idea comes from Freefall (MIT, github.com/walidboulanouar/freefall).</para>
/// </summary>
/// <param name="hear">Turns sound into text, see <see cref="Listener.HearAsync"/>.</param>
public sealed class EarlyHearing(Func<float[], CancellationToken, Task<Heard>> hear)
{
    private sealed record Run(Task<Heard> Text, CancellationTokenSource Stop);

    private readonly object _gate = new();
    // By the sound handed over, and gone together with it.
    private readonly ConditionalWeakTable<float[], Run> _ended = new();
    private Run? _open;

    /// <summary>The text of an utterance: the early one when there is one, else it is made now.</summary>
    /// <exception cref="OperationCanceledException">The stop was asked.</exception>
    public async Task<Heard> HearAsync(float[] samples, CancellationToken stop)
    {
        Run? run;
        lock (_gate) _ended.TryGetValue(samples, out run);
        if (run == null) return await hear(samples, stop).ConfigureAwait(false);

        using var asked = stop.Register(run.Stop.Cancel);
        try
        {
            Heard heard = await run.Text.WaitAsync(stop).ConfigureAwait(false);
            // A stop can come after the text was finished and before anybody asked for it.
            return run.Stop.IsCancellationRequested ? new Heard("", "", 0) : heard;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            // Forgotten in the meantime, so nothing was said.
            return new Heard("", "", 0);
        }
    }

    /// <summary>It has been quiet for a moment: the text of what was said so far is started.</summary>
    internal void Begin(float[] soFar)
    {
        lock (_gate)
        {
            Drop();
            var stop = new CancellationTokenSource();
            _open = new Run(hear(soFar, stop.Token), stop);
        }
    }

    /// <summary>The speech went on, or the ear stopped listening: the text begun is of no use.</summary>
    internal void Drop()
    {
        lock (_gate)
        {
            // The callbacks of the stop run elsewhere: this is the thread of the microphone.
            _ = _open?.Stop.CancelAsync();
            _open = null;
        }
    }

    /// <summary>The utterance is over, and nothing was said since the text was begun: the text belongs to it.</summary>
    internal void End(float[] whole)
    {
        lock (_gate)
        {
            if (_open != null) _ended.Add(whole, _open);
            _open = null;
        }
    }

    /// <summary>Ends the text of every utterance, also of those handed over already.</summary>
    internal void Forget()
    {
        lock (_gate)
        {
            Drop();
            foreach (var (_, run) in _ended) _ = run.Stop.CancelAsync();
        }
    }
}
