using System.Collections;
using System.Diagnostics;
using System.Text;

namespace VoiceDesk.Claude;

/// <summary>One running child, behind a seam so that every test runs with a fake one.</summary>
public interface ICodeChild
{
    /// <summary>Writes one line to the child. Throws when the child has ended.</summary>
    void Write(string line);

    /// <summary>The next line the child wrote, or null when it has ended.</summary>
    ValueTask<string?> ReadAsync(CancellationToken stop);

    /// <summary>True once the child is gone, whether it was ended or ended on its own.</summary>
    bool HasEnded { get; }

    /// <summary>Ends the child at once. Safe to call more than once.</summary>
    void Kill();
}

/// <summary>Starts children.</summary>
public interface ICodeLauncher
{
    ICodeChild Start(CodePlan plan);
}

/// <summary>Starts real child processes.</summary>
public sealed class CodeLauncher : ICodeLauncher
{
    public ICodeChild Start(CodePlan plan) => new CodeProcess(plan);
}

/// <summary>The real files and the real environment of this PC.</summary>
public sealed class CodeHost : ICodeHost
{
    private static readonly UTF8Encoding Plain = new(encoderShouldEmitUTF8Identifier: false);

    public IReadOnlyDictionary<string, string> Environment
    {
        get
        {
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
                if (entry.Key is string name && entry.Value is string value) all[name] = value;
            return all;
        }
    }

    public bool FileExists(string path) => File.Exists(path);
    public string ReadText(string path) => File.ReadAllText(path);
    public void WriteText(string path, string text) => File.WriteAllText(path, text, Plain);
    public void MakeFolder(string path) => Directory.CreateDirectory(path);
}

/// <summary>
/// The real child: one process that is talked to over its standard input and output, one line at a
/// time. It has no window. It gets the planned environment and nothing this process has on top.
/// </summary>
internal sealed class CodeProcess : ICodeChild
{
    private readonly Process _process;
    private readonly object _writing = new();

    public CodeProcess(CodePlan plan)
    {
        var info = new ProcessStartInfo(plan.Exe)
        {
            WorkingDirectory = plan.WorkFolder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in plan.Arguments) info.ArgumentList.Add(argument);

        // A new process inherits everything by default. The key of another tool must not ride along.
        info.Environment.Clear();
        foreach ((string name, string value) in plan.Environment) info.Environment[name] = value;

        _process = Process.Start(info) ?? throw new InvalidOperationException("Windows did not start the program.");

        // Nobody reads what it writes about itself, but a pipe that fills up would make it wait forever.
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
    }

    public void Write(string line)
    {
        lock (_writing)
        {
            if (HasEnded) throw new IOException("The child has ended.");
            _process.StandardInput.Write(line);
            _process.StandardInput.Write('\n');
            _process.StandardInput.Flush();
        }
    }

    public async ValueTask<string?> ReadAsync(CancellationToken stop) => await _process.StandardOutput.ReadLineAsync(stop);

    public bool HasEnded
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public void Kill()
    {
        try
        {
            // With everything it started itself, so that nothing of it stays behind.
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            _process.WaitForExit(1000);
        }
        catch (Exception problem) when (problem is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
        {
            // It was gone already, or it is going.
        }
    }
}
