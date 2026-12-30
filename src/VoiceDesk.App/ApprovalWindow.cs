using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VoiceDesk.Core;
using VoiceDesk.Core.Win;

namespace VoiceDesk.App;

/// <summary>
/// The question before something that cannot be undone: what will happen, in which window, and two
/// buttons. It never takes the keyboard, so nothing typed can answer it, and it is left out of screen
/// pictures. "Don't allow" takes any click. "Allow" takes only one of the person's own hand.
/// </summary>
internal sealed class ApprovalWindow : Window, IQuestionView
{
    private const int MouseActivate = 0x21; // WM_MOUSEACTIVATE
    private const int DoNotActivate = 3;    // MA_NOACTIVATE

    private readonly Func<OwnClick?> _takeClick;
    private readonly Func<long> _now;
    private readonly Func<Rect> _pill;
    private readonly Button _allow, _refuse;
    private readonly DispatcherTimer _deaf = new() { Interval = TimeSpan.FromMilliseconds(ApprovalRules.DeafMs) };

    private IntPtr _handle;
    private long _shown = long.MaxValue / 2;

    // A box in an object, so that it can be read from the hook thread in one step.
    private volatile object? _area;

    public event Action<Verdict>? Answered;

    /// <param name="takeClick">The last click of the person's own hand, given out once.</param>
    /// <param name="pill">Where the pill and its captions are, in the units of the windows.</param>
    public ApprovalWindow(Question question, Func<OwnClick?> takeClick, Func<Rect> pill, Func<long>? now = null)
    {
        _takeClick = takeClick;
        _pill = pill;
        _now = now ?? InputWatch.NowMs;
        AllowBox = BoxOfAllow;

        Title = "VoiceDesk question";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI");

        _refuse = Choice("refuseButton", "Don't allow", Color.FromRgb(0xF2, 0xF3, 0xF5), Color.FromRgb(0x1B, 0x1C, 0x20));
        _allow = Choice("allowButton", "Allow", Color.FromArgb(0, 0, 0, 0), Color.FromRgb(0xFF, 0xB0, 0x20));
        _refuse.Click += (_, _) => Answered?.Invoke(Verdict.Refused);
        _allow.Click += (_, _) => Allow();
        _allow.Opacity = 0.4;
        _deaf.Tick += (_, _) =>
        {
            _deaf.Stop();
            _allow.Opacity = 1;
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_allow);
        buttons.Children.Add(_refuse);
        var rows = new StackPanel();
        rows.Children.Add(Line("questionText", question.What, 15, 1));
        if (question.Where.Length > 0) rows.Children.Add(Line("windowText", "in " + question.Where, 12.5, 0.7));
        rows.Children.Add(buttons);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1C, 0x20)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 12, 12),
            MaxWidth = 460,
            Child = rows,
        };
        SizeChanged += (_, _) => Place();
        Closed += (_, _) =>
        {
            _deaf.Stop();
            _area = null;
        };
    }

    public ScreenBox? Area => _area is ScreenBox box ? box : null;

    public bool LeftOutOfScreenPictures { get; private set; }

    /// <summary>Where Allow is, in real pixels. The tests put a place here, since nothing is shown there.</summary>
    internal Func<ScreenBox?> AllowBox { get; set; }

    public void Open()
    {
        Show();
        Place();
        Opened();
    }

    /// <summary>The question can be read from now on.</summary>
    internal void Opened()
    {
        _takeClick(); // an older click is no answer
        _shown = _now();
        _deaf.Start();
    }

    private void Allow()
    {
        if (ApprovalRules.IsYes(_takeClick(), AllowBox(), _shown, _now())) Answered?.Invoke(Verdict.Allowed);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        WindowNative.AddStyles(_handle, WindowNative.NoActivate | WindowNative.ToolWindow);
        LeftOutOfScreenPictures = WindowNative.LeaveOutOfScreenPictures(_handle);
        HwndSource.FromHwnd(_handle)?.AddHook(Hear);
    }

    private static IntPtr Hear(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != MouseActivate) return IntPtr.Zero;
        handled = true;
        return DoNotActivate;
    }

    private void Place()
    {
        if (ActualWidth <= 0) return;
        Point at = ApprovalRules.Place(SystemParameters.WorkArea, _pill(), new Size(ActualWidth, ActualHeight));
        (Left, Top) = (at.X, at.Y);
        if (_handle != IntPtr.Zero && WindowNative.Place(_handle) is { } box) _area = box;
    }

    private ScreenBox? BoxOfAllow()
    {
        if (PresentationSource.FromVisual(_allow) == null) return null;
        Point from = _allow.PointToScreen(new Point(0, 0)), to = _allow.PointToScreen(new Point(_allow.ActualWidth, _allow.ActualHeight));
        return new ScreenBox((int)from.X, (int)from.Y, (int)(to.X - from.X), (int)(to.Y - from.Y));
    }

    private static TextBlock Line(string id, string text, double size, double strength)
    {
        var line = new TextBlock { Text = text, FontSize = size, Opacity = strength, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(line, id);
        return line;
    }

    private static Button Choice(string id, string name, Color back, Color ink)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new Thickness(14, 6, 14, 7));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var button = new Button
        {
            Content = name,
            FontSize = 14,
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(back),
            Foreground = new SolidColorBrush(ink),
            Cursor = Cursors.Hand,
            // A button that can hold the keyboard could be pressed by it.
            Focusable = false,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = border },
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, name);
        return button;
    }
}
