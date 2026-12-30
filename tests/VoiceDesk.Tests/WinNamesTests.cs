using System.Diagnostics;
using System.Windows.Automation;
using VoiceDesk.Core.Win;

namespace VoiceDesk.Tests;

/// <summary>The time limit and the rules of the name reader. Nothing here asks a real window.</summary>
public class WinNamesTests
{
    private readonly WinNames _names = new();

    [Fact]
    public void An_answer_in_time_is_given()
    {
        var part = new ScreenPart { Name = "Send" };
        Assert.Same(part, _names.Within(5000, () => part, () => "Mail"));
    }

    [Fact]
    public void A_program_that_hangs_is_given_up_and_counts_as_unread()
    {
        using var hang = new ManualResetEventSlim();
        var clock = Stopwatch.StartNew();
        ScreenPart part = _names.Within(50, () => { hang.Wait(); return new ScreenPart(); }, () => "Mail");
        hang.Set();
        Assert.False(part.Read);
        Assert.Equal("Mail", part.Window);
        Assert.True(clock.ElapsedMilliseconds < 5000);
    }

    [Fact]
    public void A_question_that_fails_counts_as_unread()
    {
        Assert.False(_names.Within(5000, () => throw new ElementNotAvailableException(), () => "Mail").Read);
        Assert.False(_names.Within(5000, () => throw new InvalidOperationException(), () => throw new InvalidOperationException()).Read);
    }

    [Fact]
    public void Questions_that_hang_do_not_pile_up()
    {
        using var hang = new ManualResetEventSlim();
        int started = 0;
        for (int i = 0; i < 10; i++)
            _names.Within(20, () => { Interlocked.Increment(ref started); hang.Wait(); return new ScreenPart(); }, () => "");
        Assert.True(started <= WinNames.MostHanging, $"{started} hang");

        hang.Set();
        Assert.True(SpinWait.SpinUntil(() => _names.Within(200, () => new ScreenPart(), () => "").Read, 5000));
    }

    [Fact]
    public void The_limit_is_the_one_that_was_asked_for() => Assert.Equal(300, WinNames.MostMs);

    [Fact]
    public void Controls_are_sorted_by_what_a_click_does()
    {
        Assert.Equal(PartKind.Button, WinNames.KindOf(ControlType.Button, false));
        Assert.Equal(PartKind.Button, WinNames.KindOf(ControlType.MenuItem, false));
        Assert.Equal(PartKind.Inert, WinNames.KindOf(ControlType.CheckBox, false));
        Assert.Equal(PartKind.Other, WinNames.KindOf(ControlType.Hyperlink, false));
        Assert.Equal(PartKind.Other, WinNames.KindOf(ControlType.Pane, false));
        Assert.Equal(PartKind.TextBox, WinNames.KindOf(ControlType.Edit, true));
        Assert.Equal(PartKind.Document, WinNames.KindOf(ControlType.Edit, false));
        Assert.Equal(PartKind.Document, WinNames.KindOf(ControlType.Document, false));
    }

    [Theory]
    [InlineData("btnDeleteAll", "btn Delete All", true)]
    [InlineData("send_button", "send button", true)]
    [InlineData("okButton", "ok Button", false)]
    public void The_name_its_maker_gave_a_button_is_better_than_none(string id, string words, bool asked)
    {
        Assert.Equal(words, WinNames.Words(id));
        Assert.Equal(asked, Risk.Click(new ScreenPart { Kind = PartKind.Button, Name = words }));
    }

    [Theory]
    [InlineData("#32770", "", false, true)]
    [InlineData("", "alert dialog", false, true)]
    [InlineData("", "диалоговое окно", false, true)]
    [InlineData("Window", "window", true, true)]
    [InlineData("Window", "window", false, false)]
    public void A_dialog_is_known_by_its_class_its_role_or_that_it_blocks(string className, string type, bool modal, bool dialog) =>
        Assert.Equal(dialog, WinNames.IsDialog(className, type, modal));

    [Fact]
    public void A_program_that_draws_itself_with_a_browser_is_known_by_its_window()
    {
        Assert.Equal("ms-teams", WinNames.Behind("msedgewebview2", () => "ms-teams"));
        Assert.Equal("slack", WinNames.Behind("slack", () => "other"));
    }

    [Fact]
    public void A_window_a_pane_and_a_list_are_no_single_thing()
    {
        foreach (ControlType type in new[] { ControlType.Window, ControlType.Pane, ControlType.List, ControlType.Document, ControlType.Group })
            Assert.True(WinNames.IsWhole(type));
        foreach (ControlType type in new[] { ControlType.ListItem, ControlType.Text, ControlType.Button, ControlType.TreeItem, ControlType.DataItem })
            Assert.False(WinNames.IsWhole(type));
    }

    /// <summary>A browser builds the names of a page only after it was asked. Until then a click would pass as one on nothing.</summary>
    [Theory]
    [InlineData("Chrome", "", "document", false, true)]
    [InlineData("Gecko", "", "document", false, true)]
    [InlineData("Win32", "Chrome_RenderWidgetHostHWND", "pane", false, true)]
    [InlineData("Win32", "MozillaWindowClass", "pane", false, true)]
    [InlineData("Chrome", "", "document", true, false)]
    [InlineData("Chrome", "", "group", false, false)]
    [InlineData("Win32", "MSPaintView", "pane", false, false)]
    [InlineData("WPF", "", "document", false, false)]
    public void A_page_without_anything_in_it_has_not_been_read(string framework, string className, string type, bool holds, bool asleep)
    {
        ControlType control = type switch { "document" => ControlType.Document, "pane" => ControlType.Pane, _ => ControlType.Group };
        Assert.Equal(asleep, WinNames.IsAsleep(framework, className, control, () => holds));
    }

    [Theory]
    [InlineData("windowsterminal", "", true)]
    [InlineData("code", "Terminal 1, pwsh", true)]
    [InlineData("code", "main.cs", false)]
    public void A_terminal_is_known_by_its_program_or_its_name(string program, string name, bool terminal) =>
        Assert.Equal(terminal, WinNames.IsTerminal(program, name));
}
