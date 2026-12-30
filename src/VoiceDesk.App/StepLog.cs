using System.Diagnostics;
using System.Globalization;
using System.IO;
using VoiceDesk.Core;

namespace VoiceDesk.App;

/// <summary>
/// Stands in front of the brain and writes one line for every round with it: how long it took, what
/// it cost and which actions came back. Never the words of the person, the text typed or a picture.
/// </summary>
internal sealed class StepLog : IBrain
{
    private readonly IBrain _brain;
    private readonly Action<string> _write;
    private readonly Func<DateTime> _now;

    public StepLog(IBrain brain, Action<string> write, Func<DateTime>? now = null)
    {
        _brain = brain;
        _write = write;
        _now = now ?? (() => DateTime.Now);
    }

    public async Task<BrainTurn> NextAsync(BrainInput input, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        long pictures = (input.Screen?.Bytes.Length ?? 0) + input.Answers.Sum(answer => (long)(answer.Picture?.Bytes.Length ?? 0));
        try
        {
            BrainTurn turn = await _brain.NextAsync(input, stop);
            BrainUse use = turn.Use ?? BrainUse.None;
            Line(FormattableString.Invariant(
                $"seconds={clock.Elapsed.TotalSeconds:0.00} pictures={pictures} in={use.TokensIn} out={use.TokensOut} cached={use.CacheRead} calls={turn.Calls.Count} actions={string.Join(",", turn.Calls.Select(call => call.Name))} said={(turn.Text.Length > 0 ? "yes" : "no")} refused={(turn.Refused ? "yes" : "no")}"));
            return turn;
        }
        catch (Exception problem)
        {
            string how = problem is OperationCanceledException ? "stopped" : "failed=" + problem.GetType().Name;
            Line(FormattableString.Invariant($"seconds={clock.Elapsed.TotalSeconds:0.00} {how}"));
            throw;
        }
    }

    public void Forget()
    {
        _brain.Forget();
        Line("fresh conversation");
    }

    private void Line(string what)
    {
        try
        {
            _write(_now().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + what);
        }
        catch (Exception)
        {
            // The log is a convenience. A full disk must not stop a command.
        }
    }

    /// <summary>Adds lines to one file per day in the log folder.</summary>
    public static Action<string> ToFolder(string folder, string name = "steps")
    {
        var one = new object();
        return line =>
        {
            // Lines come from several threads at once.
            lock (one)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{name}-{DateTime.Now:yyyy-MM-dd}.log"), line + Environment.NewLine);
            }
        };
    }
}
