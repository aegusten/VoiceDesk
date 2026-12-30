using VoiceDesk.Core;
using VoiceDesk.Speech;

namespace VoiceDesk.App;

/// <summary>
/// What becomes of each thing the open microphone hears. While a task runs, talk in the room must not
/// end it: only words that plainly break in do. Other words wait and run next: the
/// newest ones only, together with what was said right before them.
/// </summary>
internal sealed class LiveTalk
{
    private static readonly HashSet<string> BreakIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "stop", "no", "wait", "cancel", "стоп", "нет", "стой", "подожди", "отмена", "хватит",
    };

    private readonly Func<float[], CancellationToken, Task<Heard>> _hear;
    private readonly Func<string, Task> _command;
    private readonly Func<bool> _busy;
    private readonly Func<bool> _asked, _typing;
    private readonly Action<string> _problem;
    private readonly object _gate = new();
    private CancellationTokenSource _on = new();
    private string? _next;

    /// <summary>When the waiting words were heard, in milliseconds of the system clock.</summary>
    private long _nextAt;

    /// <summary>Words that follow the waiting ones within this time are the rest of the same sentence.</summary>
    private const int SameSentenceMs = 6000;
    private const int MostWaiting = 600;

    public LiveTalk(Func<float[], CancellationToken, Task<Heard>> hear, Func<string, Task> command, Func<bool> busy, Func<bool> asked, Func<bool> typing, Action<string> problem)
    {
        _hear = hear;
        _command = command;
        _busy = busy;
        _asked = asked;
        _typing = typing;
        _problem = problem;
    }

    public static bool BreaksIn(string words)
    {
        string first = words.Split(new[] { ' ', ',', '.', '!', '?' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return BreakIn.Contains(first);
    }

    /// <summary>True when the last word is stop, or a word like cancel stands alone: the open microphone may have caught other talk before it.</summary>
    public static bool EndsInStop(string words) =>
        words.Split(new[] { ' ', ',', '.', '!', '?' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.ToLowerInvariant() is "stop" or "стоп"
        || BreakIn.Contains(words.Trim().TrimEnd('.', '!'));

    public async Task UtteranceAsync(float[] samples)
    {
        CancellationToken on;
        lock (_gate) on = _on.Token;
        try
        {
            Heard heard = await _hear(samples, on);
            if (on.IsCancellationRequested) return;
            if (heard.Problem != null)
            {
                _problem(heard.Problem);
                return;
            }
            string words = (heard.Text ?? "").Trim();
            // A command would take the keyboard away from a person who types.
            if (words.Length == 0 || _typing()) return;

            if (_busy() && EndsInStop(words)) words = "stop";

            lock (_gate)
            {
                if (_busy() && !BreaksIn(words))
                {
                    long now = Environment.TickCount64;
                    bool more = _next != null && now - _nextAt <= SameSentenceMs && _next.Length + words.Length < MostWaiting;
                    _next = more ? _next + " " + words : words;
                    _nextAt = now;
                    return;
                }
                if (on.IsCancellationRequested) return;
                _next = null;
            }
            await _command(words);
        }
        catch (OperationCanceledException) when (on.IsCancellationRequested)
        {
        }
        catch (Exception problem)
        {
            _problem(problem.Message);
        }
    }

    /// <summary>Nothing runs any more: the words that waited get their turn.</summary>
    public Task IdleAsync()
    {
        string? words;
        lock (_gate)
        {
            if (_busy()) return Task.CompletedTask;
            (words, _next) = (_next, null);
            // Said before the question was asked, so it cannot be the answer to it.
            if (_asked() || _typing()) return Task.CompletedTask;
        }
        return words == null ? Task.CompletedTask : _command(words);
    }

    /// <summary>A stop, or the microphone was turned off: nothing heard before this may still start something.</summary>
    public void Drop()
    {
        lock (_gate)
        {
            _on.Cancel();
            _on = new CancellationTokenSource();
            _next = null;
        }
    }
}
