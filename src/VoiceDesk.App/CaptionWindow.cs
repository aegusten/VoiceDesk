using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace VoiceDesk.App;

/// <summary>
/// The words next to the pill: what was heard, and what VoiceDesk does or answers. White on the
/// screen, never in the way of a click, left out of screen pictures, and gone when they are old.
/// </summary>
internal sealed class CaptionWindow : Window
{
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(350);

    private readonly TextBlock _heard = Line(14, 0.72);
    private readonly TextBlock _said = Line(17, 1);
    private readonly DispatcherTimer _old = new();

    public CaptionWindow()
    {
        Title = "VoiceDesk captions";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Opacity = 0;

        var rows = new StackPanel();
        rows.Children.Add(_heard);
        rows.Children.Add(_said);
        Content = new Border
        {
            // Faint, so that white words can be read on a white page as well.
            Background = new SolidColorBrush(Color.FromArgb(0x9C, 0x12, 0x13, 0x16)),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 10, 16, 11),
            Child = rows,
        };
        AutomationProperties.SetAutomationId(_heard, "heardText");
        AutomationProperties.SetAutomationId(_said, "saidText");
        _old.Tick += (_, _) => Leave();
    }

    public bool LeftOutOfScreenPictures { get; private set; }

    public void Heard(string words)
    {
        Put(_heard, PillRules.Cut(words, PillRules.MostHeard));
        Put(_said, "");
        Appear();
    }

    public void Says(string words, bool problem = false)
    {
        Put(_said, PillRules.Cut(words, PillRules.MostSaid));
        _said.Foreground = problem ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB4, 0x9E)) : Brushes.White;
        Appear();
    }

    /// <summary>The words are finished: they fade once there was time to read them.</summary>
    public void Finish()
    {
        if (Opacity <= 0 && !IsVisible) return;
        _old.Interval = PillRules.Stays(_said.Text.Length + _heard.Text.Length / 2);
        _old.Stop();
        _old.Start();
    }

    public void Leave()
    {
        _old.Stop();
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, Fade));
    }

    private void Appear()
    {
        _old.Stop();
        if (_heard.Text.Length + _said.Text.Length == 0)
        {
            Leave();
            return;
        }
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        WindowNative.AddStyles(handle, WindowNative.Transparent | WindowNative.NoActivate | WindowNative.ToolWindow);
        LeftOutOfScreenPictures = WindowNative.LeaveOutOfScreenPictures(handle);
    }

    private static void Put(TextBlock line, string text)
    {
        line.Text = text;
        line.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Line(double size, double strength) => new()
    {
        FontFamily = new FontFamily("Segoe UI"),
        FontSize = size,
        Foreground = Brushes.White,
        Opacity = strength,
        MaxWidth = 460,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 5, ShadowDepth = 0, Opacity = 0.9 },
    };
}
