using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace VoiceDesk.Tests;

/// <summary>
/// The live tests share the one real mouse and keyboard, so they run one at a time and next to no
/// other test. Any other test that moves the real mouse belongs in this collection too.
/// </summary>
[CollectionDefinition("Desktop", DisableParallelization = true)]
public class DesktopCollection
{
}

/// <summary>What the test window says about itself in its state file.</summary>
internal sealed record TargetState(
    long Seq,
    bool Ready,
    int Clicks,
    int RightClicks,
    int DoubleClicks,
    string Text,
    int FirstRow,
    double Slider,
    string LastKeys,
    string Held,
    IReadOnlyDictionary<string, ScreenBox> Boxes,
    string? Error)
{
    public static TargetState Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        var boxes = new Dictionary<string, ScreenBox>();
        foreach (JsonProperty box in root.GetProperty("boxes").EnumerateObject())
        {
            int[] n = box.Value.EnumerateArray().Select(value => value.GetInt32()).ToArray();
            boxes[box.Name] = new ScreenBox(n[0], n[1], n[2], n[3]);
        }

        return new TargetState(
            root.GetProperty("seq").GetInt64(),
            root.GetProperty("ready").GetBoolean(),
            root.GetProperty("clicks").GetInt32(),
            root.GetProperty("rightClicks").GetInt32(),
            root.GetProperty("doubleClicks").GetInt32(),
            root.GetProperty("text").GetString() ?? "",
            root.GetProperty("firstRow").GetInt32(),
            root.GetProperty("slider").GetDouble(),
            root.GetProperty("lastKeys").GetString() ?? "",
            root.GetProperty("held").GetString() ?? "",
            boxes,
            root.TryGetProperty("error", out JsonElement error) ? error.GetString() : null);
    }

    /// <summary>The rectangle of a control, in real screen pixels.</summary>
    public ScreenBox Box(string name) =>
        Boxes.TryGetValue(name, out ScreenBox box) ? box : throw new KeyNotFoundException($"The test window names no box \"{name}\".");

    public (int X, int Y) Middle(string name)
    {
        ScreenBox box = Box(name);
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    /// <summary>One line for the message of a failed wait.</summary>
    public string Summary() =>
        $"clicks {Clicks}, right {RightClicks}, double {DoubleClicks}, text \"{Text}\", first row {FirstRow}, " +
        $"slider {Slider:0.#}, last keys \"{LastKeys}\", held \"{Held}\"";
}

/// <summary>Starts the test window, reads the state it writes, and stops it.</summary>
internal sealed class TargetApp : IDisposable
{
    public const string Title = "VoiceDesk test window";

    private readonly Process _process;
    private readonly string _stateFile;

    private TargetApp(Process process, string stateFile)
    {
        _process = process;
        _stateFile = stateFile;
    }

    /// <summary>
    /// Where the build puts the test window. It is built before the tests but not copied next to
    /// them, so it sits in its own project folder, under the same configuration and framework.
    /// </summary>
    public static string ExePath()
    {
        const string mine = "VoiceDesk.Tests";
        char slash = Path.DirectorySeparatorChar;
        string here = AppContext.BaseDirectory.TrimEnd(slash, Path.AltDirectorySeparatorChar);

        int at = here.LastIndexOf(slash + mine + slash, StringComparison.OrdinalIgnoreCase);
        if (at < 0) throw new InvalidOperationException($"The tests do not run from their project folder: {here}");

        string tests = here[..at], rest = here[(at + mine.Length + 2)..];
        return Path.Combine(tests, "VoiceDesk.TestTarget", rest, "VoiceDesk.TestTarget.exe");
    }

    /// <summary>Shows the test window and comes back when it has told where its controls are.</summary>
    public static TargetApp Start()
    {
        string exe = ExePath();
        if (!File.Exists(exe)) throw new FileNotFoundException("The test window is not built.", exe);

        string stateFile = Path.Combine(Path.GetTempPath(), $"voicedesk-test-window-{Guid.NewGuid():N}.json");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.ArgumentList.Add(stateFile);
        // The window closes by itself when this test run ends, also when it ends badly.
        start.ArgumentList.Add(Environment.ProcessId.ToString());

        Process process = Process.Start(start) ?? throw new InvalidOperationException("The test window did not start.");
        var app = new TargetApp(process, stateFile);
        try
        {
            app.WaitFor(state => state.Ready, "the test window to show", 20_000);
            return app;
        }
        catch
        {
            app.Dispose();
            throw;
        }
    }

    /// <summary>The newest state, or null when the file is not there yet or is being replaced.</summary>
    public TargetState? Read()
    {
        try
        {
            using var stream = new FileStream(_stateFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            return json.Length == 0 ? null : TargetState.Parse(json);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public TargetState State() => WaitFor(_ => true, "the state of the test window");

    /// <summary>Reads the state until it is as wanted. Fails with the last state it saw.</summary>
    public TargetState WaitFor(Func<TargetState, bool> wanted, string what, int timeoutMs = 4000)
    {
        var clock = Stopwatch.StartNew();
        TargetState? last = null;
        while (true)
        {
            last = Read() ?? last;
            if (last?.Error != null) throw new InvalidOperationException($"The test window failed: {last.Error}");
            if (last != null && wanted(last)) return last;
            if (_process.HasExited)
                throw new InvalidOperationException($"The test window ended (exit code {_process.ExitCode}) while waiting for {what}.");
            if (clock.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"Waited {timeoutMs} ms for {what}. Last state: {last?.Summary() ?? "none"}.");
            Thread.Sleep(20);
        }
    }

    public void Minimize() => DesktopNative.ShowWindow(Window(), DesktopNative.SW_MINIMIZE);

    public void Restore() => DesktopNative.ShowWindow(Window(), DesktopNative.SW_RESTORE);

    private IntPtr Window()
    {
        _process.Refresh();
        IntPtr window = _process.MainWindowHandle;
        return window != IntPtr.Zero ? window : throw new InvalidOperationException("The test window has no window handle.");
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.CloseMainWindow();
                if (!_process.WaitForExit(2000)) _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch (InvalidOperationException)
        {
            // It is gone already.
        }
        finally
        {
            _process.Dispose();
            foreach (string file in new[] { _stateFile, _stateFile + ".new" })
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
                {
                    // A leftover file in the temp folder harms nothing.
                }
            }
        }
    }
}

/// <summary>Windows calls only the live tests need.</summary>
internal static class DesktopNative
{
    public const int SW_MINIMIZE = 6, SW_RESTORE = 9;
    public const int VK_CAPITAL = 0x14;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// Makes this test run see real pixels on every screen, like the program does through its
    /// manifest. Windows refuses when it is too late for that, which changes nothing at 100% scale.
    /// </summary>
    public static void SeeRealPixels() => SetProcessDpiAwarenessContext(new IntPtr(-4));

    /// <summary>True while the key is down, whoever pressed it.</summary>
    public static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Whether the Caps Lock light is on. Asked from a fresh thread each time: a thread keeps its
    /// own picture of the keyboard, and one that reads no messages may hold an old one.
    /// </summary>
    public static bool CapsLockOn()
    {
        bool on = false;
        var asker = new Thread(() => on = (GetKeyState(VK_CAPITAL) & 1) != 0);
        asker.Start();
        asker.Join();
        return on;
    }
}
