using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VoiceDesk.Local;

/// <summary>Starts the program that runs the model. Tests put a fake here, so no test starts a real one.</summary>
internal interface IRunner
{
    /// <summary>
    /// Starts the program and comes back at once, while the model is still loading.
    /// Throws <see cref="RunnerProblem"/> with plain words when it cannot be started.
    /// </summary>
    IRunning Start(LocalSettings settings);
}

/// <summary>The running program. Disposing it stops the program.</summary>
internal interface IRunning : IDisposable
{
    /// <summary>Where it listens, always on this PC only.</summary>
    Uri Address { get; }

    /// <summary>The key it wants with every request. Empty when it wants none.</summary>
    string Key { get; }

    bool Alive { get; }

    /// <summary>The last lines it wrote, for a problem text.</summary>
    string LastWords { get; }
}

/// <summary>The program could not be started. The message is in plain words, fit to show to the person.</summary>
internal sealed class RunnerProblem : Exception
{
    public RunnerProblem(string text, Exception? inner = null) : base(text, inner) { }
}

/// <summary>Runs llama-server from llama.cpp as a child process of VoiceDesk.</summary>
internal sealed class LlamaRunner : IRunner
{
    public IRunning Start(LocalSettings settings)
    {
        int port = FreePort();

        // A fresh key each start, so nothing else on this PC (a web page, say) can use the model's address.
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return Launch(settings.Runner, Arguments(settings, port), new Uri($"http://127.0.0.1:{port}/"), key);
    }

    /// <summary>What the program is started with.</summary>
    internal static IReadOnlyList<string> Arguments(LocalSettings settings, int port)
    {
        var arguments = new List<string>
        {
            "-m", settings.Model, "--mmproj", settings.Vision,
            "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture),
            "-c", settings.ContextTokens.ToString(CultureInfo.InvariantCulture),
            "-ngl", settings.GpuLayers.ToString(CultureInfo.InvariantCulture),
            // One conversation at a time, so all the room goes to it.
            "-np", "1",
        };
        arguments.AddRange(settings.MoreArguments);
        return arguments;
    }

    /// <summary>A port on this PC that nobody listens on right now.</summary>
    internal static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static bool Secret(string name) =>
        name.EndsWith("_API_KEY", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_TOKEN", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("_SECRET", StringComparison.OrdinalIgnoreCase);

    /// <summary>Starts a program without a window, with the key in its environment, and keeps its last lines.</summary>
    internal static LlamaProcess Launch(string program, IEnumerable<string> arguments, Uri address, string key)
    {
        var process = new Process();
        try
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = program,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(program) is { Length: > 0 } folder ? folder : "",
            };
            foreach (string argument in arguments) process.StartInfo.ArgumentList.Add(argument);

            // Keys of other services, such as the one for the brain in the cloud, are none of this program's business.
            IDictionary<string, string?> environment = process.StartInfo.Environment;
            foreach (string name in environment.Keys.Where(Secret).ToList()) environment.Remove(name);

            // Its own key goes in the environment and not on the command line, where every program on this PC could read it.
            environment["LLAMA_API_KEY"] = key;

            var running = new LlamaProcess(process, address, key);
            process.Start();
            running.Started();
            return running;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            process.Dispose();
            throw new RunnerProblem($"The model program could not be started: {program}. {e.Message}", e);
        }
    }
}

/// <summary>The child process. It dies with VoiceDesk, also when VoiceDesk is killed.</summary>
internal sealed class LlamaProcess : IRunning
{
    private const int LinesKept = 6, LineLength = 240;

    private readonly Process _process;
    private readonly Queue<string> _lines = new();
    private IntPtr _job;
    private bool _stopped;

    internal LlamaProcess(Process process, Uri address, string key)
    {
        _process = process;
        Address = address;
        Key = key;
        process.OutputDataReceived += (_, line) => Heard(line.Data);
        process.ErrorDataReceived += (_, line) => Heard(line.Data);
    }

    public Uri Address { get; }
    public string Key { get; }

    /// <summary>The number Windows gave the process.</summary>
    public int Id { get; private set; }

    public bool Alive
    {
        get
        {
            if (_stopped) return false;
            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public string LastWords
    {
        get
        {
            lock (_lines) return string.Join(" | ", _lines);
        }
    }

    /// <summary>True when Windows will end the process together with VoiceDesk.</summary>
    internal bool TiedToUs => _job != IntPtr.Zero;

    /// <summary>Lets go of the job, the way Windows does when VoiceDesk ends. The process ends with it.</summary>
    internal void CutTie()
    {
        Job.Close(_job);
        _job = IntPtr.Zero;
    }

    /// <summary>Called once the process runs: reads what it writes and ties its life to ours.</summary>
    internal void Started()
    {
        Id = _process.Id;
        _job = Job.KillWithUs(_process);

        // Read as it comes. A program whose output nobody reads stops as soon as the pipe is full.
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    private void Heard(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        string kept = line.Trim();
        lock (_lines)
        {
            _lines.Enqueue(kept.Length <= LineLength ? kept : kept[..LineLength]);
            while (_lines.Count > LinesKept) _lines.Dequeue();
        }
    }

    public void Dispose()
    {
        if (_stopped) return;
        _stopped = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // It was gone already, or Windows will not let us. The job below still takes it down.
        }

        CutTie();
        _process.Dispose();
    }

    /// <summary>
    /// A Windows job that kills what is in it when its last handle closes. VoiceDesk holds the only
    /// handle, so the model program cannot outlive it and keep the graphics memory, however VoiceDesk ends.
    /// </summary>
    private static class Job
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;

        public static IntPtr KillWithUs(Process process)
        {
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;

            var limits = new ExtendedLimits { Basic = { LimitFlags = KillOnJobClose } };
            try
            {
                if (SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>())
                    && AssignProcessToJobObject(job, process.Handle))
                    return job;
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception)
            {
                // The process ended before it could be tied. Nothing left to guard.
            }

            CloseHandle(job);
            return IntPtr.Zero;
        }

        public static void Close(IntPtr job)
        {
            if (job != IntPtr.Zero) CloseHandle(job);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
