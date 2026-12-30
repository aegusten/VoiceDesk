using VoiceDesk.Core;
using VoiceDesk.Core.Win;

namespace VoiceDesk.App;

/// <summary>One question on the screen. All of it runs on the thread of the windows, but <see cref="Area"/> may be read from any.</summary>
internal interface IQuestionView
{
    /// <summary>The person answered with a button of the question.</summary>
    event Action<Verdict>? Answered;

    /// <summary>Where it is on the screen, in real pixels. Null while it is not shown.</summary>
    ScreenBox? Area { get; }

    void Open();
    void Close();
}

/// <summary>
/// Puts a question on the screen and waits for the person. While it is there, their way to it and
/// their click on it are no take-over. A key, or a click anywhere else, is one: it ends the question.
/// </summary>
internal sealed class Approver : IApprover
{
    private const int PollMs = 50;

    private readonly InputWatch _input;
    private readonly Func<Action, Task> _onWindows;
    private readonly Func<Question, IQuestionView> _make;
    private readonly Func<long> _now;

    /// <param name="onWindows">Runs work on the thread of the windows and ends when it is done.</param>
    /// <param name="make">Builds the question. Called on the thread of the windows.</param>
    public Approver(InputWatch input, Func<Action, Task> onWindows, Func<Question, IQuestionView> make, Func<long>? now = null)
    {
        _input = input;
        _onWindows = onWindows;
        _make = make;
        _now = now ?? InputWatch.NowMs;
    }

    /// <summary>Asks next to the pill. The watch must be running, or nothing is ever allowed.</summary>
    public static Approver NextTo(PillWindow pill, InputWatch input) => new(input,
        work => pill.Dispatcher.InvokeAsync(work).Task,
        question => new ApprovalWindow(question, input.TakeClick, () => pill.Taken));

    public async Task<Verdict> AskAsync(Question question, CancellationToken stop)
    {
        var answer = new TaskCompletionSource<Verdict>(TaskCreationOptions.RunContinuationsAsynchronously);
        IQuestionView? view = null;
        long asked = _now();

        void Else(PersonInput kind, int x, int y, long at)
        {
            // What still waited in the queue happened before the question. Turning the wheel is reading on.
            if (at > asked && (kind is PersonInput.Key or PersonInput.Button)) answer.TrySetResult(Verdict.TookOver);
        }

        _input.Person += Else;
        _input.Excused = (kind, x, y) => ApprovalRules.Excused(kind, x, y, Volatile.Read(ref view)?.Area);
        try
        {
            Verdict verdict;
            try
            {
                await _onWindows(() =>
                {
                    IQuestionView made = _make(question);
                    made.Answered += given => answer.TrySetResult(given);
                    Volatile.Write(ref view, made);
                    made.Open();
                });
                using (stop.Register(() => answer.TrySetCanceled(stop))) verdict = await answer.Task;
            }
            finally
            {
                // Gone before anything is done, so that nothing we click can land on it.
                await _onWindows(() => view?.Close());
            }

            // The hand that clicked is still on the mouse and moves on. That is no take-over yet either.
            while (verdict != Verdict.TookOver && _now() - _input.LastTouchMs is >= 0 and < ApprovalRules.StillMs)
                await Task.Delay(PollMs, stop);
            return verdict;
        }
        finally
        {
            _input.Excused = null;
            _input.Person -= Else;
        }
    }
}
