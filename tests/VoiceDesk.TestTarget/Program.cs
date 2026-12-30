using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VoiceDesk.TestTarget;

internal static class Program
{
    // Held here so the watch on the starter is not collected while the window lives.
    private static Process? _starter;

    /// <summary>
    /// A small window for the live tests to click and type in. First argument: the file it writes
    /// its state to. Second argument: the number of the process that started it. When that process
    /// ends, the window closes too, so a test run that breaks leaves nothing on the screen.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        string? stateFile = args.Length > 0 ? args[0] : null;
        if (args.Length > 1 && int.TryParse(args[1], out int starter) && !EndWith(starter)) return 0;

        var app = new Application();
        app.DispatcherUnhandledException += (_, e) =>
        {
            // The tests cannot look into this program. They read what went wrong from the state file.
            StateFile.TryWrite(stateFile, StateFile.Json(0, false, 0, 0, 0, "", 0, 0, "", "", new Dictionary<string, int[]>(), e.Exception.ToString()));
            e.Handled = true;
            app.Shutdown(1);
        };
        return app.Run(new TargetWindow(stateFile));
    }

    /// <summary>Ends this program when the starter ends. False when the starter is gone already.</summary>
    private static bool EndWith(int starter)
    {
        try
        {
            _starter = Process.GetProcessById(starter);
            _starter.EnableRaisingEvents = true;
            _starter.Exited += (_, _) => Environment.Exit(0);
            return !_starter.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>
/// The test window: a few big, plain controls, each of which counts or keeps what was done to it.
/// After every change the whole state goes to the state file, with the place of every control in
/// real screen pixels, so a test knows where to point without guessing.
/// </summary>
internal sealed class TargetWindow : Window
{
    private readonly string? _stateFile;
    private readonly Grid _all = new();
    private readonly Button _seven;
    private readonly Border _right, _double;
    private readonly TextBox _text;
    private readonly PasswordBox _secret;
    private readonly ListBox _list;
    private readonly Slider _slider;
    private readonly TextBlock _status;
    private readonly DispatcherTimer _retry;

    private long _seq;
    private int _clicks, _rightClicks, _doubleClicks, _firstRow = 1;
    private string _lastKeys = "";
    private bool _ready, _unwritten;

    public TargetWindow(string? stateFile)
    {
        _stateFile = stateFile;

        Title = "VoiceDesk test window";
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 200;
        Top = 150;
        Width = 900;
        Height = 620;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;

        _status = new TextBlock { FontSize = 14, Foreground = Brushes.Gray, Margin = new Thickness(8, 0, 8, 6) };

        _seven = new Button { Content = "Seven", FontSize = 30, Margin = new Thickness(8) };
        _seven.Click += (_, _) =>
        {
            _clicks++;
            Changed();
        };

        _right = Area("Right click here", Brushes.LightSalmon);
        _right.MouseRightButtonUp += (_, _) =>
        {
            _rightClicks++;
            Changed();
        };

        _double = Area("Double click here", Brushes.LightGreen);
        _double.MouseLeftButtonDown += (_, e) =>
        {
            // The second press of a double click. A third quick press counts 3 and adds nothing.
            if (e.ClickCount != 2) return;
            _doubleClicks++;
            Changed();
        };

        _text = new TextBox { FontSize = 24, Margin = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Center };
        _text.TextChanged += (_, _) => Changed();

        // A password box, so the live tests can show that VoiceDesk knows one when it has the focus.
        _secret = new PasswordBox { FontSize = 24, Margin = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Center };

        _list = new ListBox { FontSize = 20, Margin = new Thickness(8) };
        for (int row = 1; row <= 300; row++) _list.Items.Add($"Row {row}");
        // Scrolling by whole rows makes the scroll offset the number of the first row in view.
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Item);
        ScrollViewer.SetCanContentScroll(_list, true);
        _list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            _firstRow = (int)e.VerticalOffset + 1;
            Changed();
        }));

        // Two menus with an item called Delete, that deletes nothing: one of WPF and one of Windows itself.
        var delete = new MenuItem { Header = "Delete" };
        delete.Click += (_, _) => Chosen();
        _list.ContextMenu = new ContextMenu { Items = { new MenuItem { Header = "Open" }, delete } };
        _double.MouseRightButtonUp += (_, _) =>
        {
            if (WindowsMenu.Show(new System.Windows.Interop.WindowInteropHelper(this).Handle, "Open", "Delete") == 2) Chosen();
        };

        // Drawn at twice its size, so the part to drag is easy to hit.
        _slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Margin = new Thickness(24, 8, 24, 8),
            VerticalAlignment = VerticalAlignment.Center,
            LayoutTransform = new ScaleTransform(2, 2),
        };
        _slider.ValueChanged += (_, _) => Changed();

        var top = new UniformGrid { Rows = 1, Columns = 3 };
        top.Children.Add(_seven);
        top.Children.Add(_right);
        top.Children.Add(_double);

        Row(top, new GridLength(120));
        Row(_text, new GridLength(64));
        Row(_secret, new GridLength(64));
        Row(_list, new GridLength(1, GridUnitType.Star));
        Row(_slider, new GridLength(72));
        Row(_status, GridLength.Auto);
        Content = _all;

        PreviewKeyDown += (_, e) =>
        {
            Key key = e.Key switch
            {
                Key.System => e.SystemKey,
                Key.ImeProcessed => e.ImeProcessedKey,
                _ => e.Key,
            };
            string held = Held();
            _lastKeys = IsModifier(key) ? held : (held.Length > 0 ? held + "+" : "") + key.ToString().ToLowerInvariant();
            Changed();
        };
        PreviewKeyUp += (_, _) => Changed();
        LocationChanged += (_, _) => Changed();

        // Only now does every control have its place on the screen.
        ContentRendered += (_, _) =>
        {
            _ready = true;
            Changed();
        };

        // A reader may hold the state file for a moment. What could not be written goes out a little later.
        _retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _retry.Tick += (_, _) => Write();
        _retry.Start();
        Closed += (_, _) => _retry.Stop();
    }

    private static Border Area(string label, Brush color) => new()
    {
        Background = color,
        Margin = new Thickness(8),
        Child = new TextBlock
        {
            Text = label,
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private void Row(UIElement element, GridLength height)
    {
        Grid.SetRow(element, _all.RowDefinitions.Count);
        _all.RowDefinitions.Add(new RowDefinition { Height = height });
        _all.Children.Add(element);
    }

    private static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    /// <summary>The modifier keys that are down right now, like "ctrl+shift". Empty when none is.</summary>
    private static string Held()
    {
        ModifierKeys keys = Keyboard.Modifiers;
        var names = new List<string>();
        if (keys.HasFlag(ModifierKeys.Control)) names.Add("ctrl");
        if (keys.HasFlag(ModifierKeys.Alt)) names.Add("alt");
        if (keys.HasFlag(ModifierKeys.Shift)) names.Add("shift");
        if (keys.HasFlag(ModifierKeys.Windows)) names.Add("win");
        return string.Join("+", names);
    }

    private void Chosen()
    {
        _lastKeys = "menu delete";
        Changed();
    }

    private void Changed()
    {
        _seq++;
        _unwritten = true;
        _status.Text = $"clicks {_clicks}   right {_rightClicks}   double {_doubleClicks}   first row {_firstRow}   " +
            $"slider {_slider.Value:0}   keys {_lastKeys}";
        Write();
    }

    private void Write()
    {
        if (!_unwritten) return;
        string json = StateFile.Json(_seq, _ready, _clicks, _rightClicks, _doubleClicks, _text.Text, _firstRow, _slider.Value,
            _lastKeys, Held(), Boxes(), null);
        if (StateFile.TryWrite(_stateFile, json)) _unwritten = false;
    }

    /// <summary>Where each control is on the screen: left, top, width, height in real pixels.</summary>
    private Dictionary<string, int[]> Boxes()
    {
        var boxes = new Dictionary<string, int[]>();
        if (!_ready || PresentationSource.FromVisual(this) == null) return boxes;

        Add("window", _all);
        Add("seven", _seven);
        Add("right", _right);
        Add("double", _double);
        Add("text", _text);
        Add("password", _secret);
        Add("list", _list);
        Add("slider", _slider);
        if ((_slider.Template?.FindName("PART_Track", _slider) as Track)?.Thumb is Thumb thumb) Add("thumb", thumb);
        return boxes;

        void Add(string name, FrameworkElement element)
        {
            Point from = element.PointToScreen(new Point(0, 0));
            Point to = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            boxes[name] = new[]
            {
                (int)Math.Round(from.X), (int)Math.Round(from.Y), (int)Math.Round(to.X - from.X), (int)Math.Round(to.Y - from.Y),
            };
        }
    }
}

/// <summary>A menu of Windows itself, as the file manager and most older programs use it.</summary>
internal static class WindowsMenu
{
    private const uint ReturnChoice = 0x100; // TPM_RETURNCMD

    /// <summary>Shows the menu at the mouse and gives the number of the chosen item, from 1. 0 when it was closed.</summary>
    public static int Show(IntPtr window, params string[] items)
    {
        IntPtr menu = CreatePopupMenu();
        for (int i = 0; i < items.Length; i++) AppendMenuW(menu, 0, (UIntPtr)(uint)(i + 1), items[i]);
        GetCursorPos(out Spot at);
        SetForegroundWindow(window);
        int chosen = TrackPopupMenu(menu, ReturnChoice, at.X, at.Y, 0, window, IntPtr.Zero);
        DestroyMenu(menu);
        return chosen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Spot
    {
        public int X, Y;
    }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Spot at);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int zero, IntPtr window, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
}

/// <summary>The state file: one JSON object, written whole each time.</summary>
internal static class StateFile
{
    /// <summary>The tests read these names in TargetState.Parse. A plain test holds the two together.</summary>
    public static string Json(long seq, bool ready, int clicks, int rightClicks, int doubleClicks, string text, int firstRow,
        double slider, string lastKeys, string held, IDictionary<string, int[]> boxes, string? error)
    {
        using var bytes = new MemoryStream();
        using (var json = new Utf8JsonWriter(bytes))
        {
            json.WriteStartObject();
            json.WriteNumber("seq", seq);
            json.WriteBoolean("ready", ready);
            json.WriteNumber("clicks", clicks);
            json.WriteNumber("rightClicks", rightClicks);
            json.WriteNumber("doubleClicks", doubleClicks);
            json.WriteString("text", text);
            json.WriteNumber("firstRow", firstRow);
            json.WriteNumber("slider", slider);
            json.WriteString("lastKeys", lastKeys);
            json.WriteString("held", held);
            json.WriteStartObject("boxes");
            foreach (var (name, box) in boxes)
            {
                json.WriteStartArray(name);
                foreach (int number in box) json.WriteNumberValue(number);
                json.WriteEndArray();
            }
            json.WriteEndObject();
            if (error != null) json.WriteString("error", error);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>Replaces the file in one step, so a reader never sees half of it. False when the file was busy.</summary>
    public static bool TryWrite(string? path, string json)
    {
        if (path == null) return true;
        try
        {
            string fresh = path + ".new";
            File.WriteAllText(fresh, json);
            File.Move(fresh, path, overwrite: true);
            return true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
