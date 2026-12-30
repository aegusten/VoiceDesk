namespace VoiceDesk.Tests;

public class KeysTests
{
    /// <summary>The presses a text gives. Fails the test with the parser's own words when it gives none.</summary>
    private static int[][] Presses(string text)
    {
        List<int[]>? presses = Keys.Parse(text, out string problem);
        Assert.True(presses != null, problem);
        Assert.Equal("", problem);
        return presses!.ToArray();
    }

    private static int[] One(string text) => Assert.Single(Presses(text));

    [Theory]
    [InlineData("Return", 0x0D)]
    [InlineData("Tab", 0x09)]
    [InlineData("Escape", 0x1B)]
    [InlineData("BackSpace", 0x08)]
    [InlineData("Delete", 0x2E)]
    [InlineData("Insert", 0x2D)]
    [InlineData("space", 0x20)]
    [InlineData("Home", 0x24)]
    [InlineData("End", 0x23)]
    [InlineData("Up", 0x26)]
    [InlineData("Down", 0x28)]
    [InlineData("Left", 0x25)]
    [InlineData("Right", 0x27)]
    [InlineData("Page_Up", 0x21)]
    [InlineData("Page_Down", 0x22)]
    [InlineData("Prior", 0x21)]
    [InlineData("Next", 0x22)]
    [InlineData("super", 0x5B)]
    [InlineData("KP_Enter", 0x0D)]
    [InlineData("KP_5", 0x65)]
    [InlineData("minus", 0xBD)]
    [InlineData("a", 0x41)]
    [InlineData("z", 0x5A)]
    [InlineData("0", 0x30)]
    [InlineData("9", 0x39)]
    public void A_key_name_gives_its_Windows_key(string name, int key)
    {
        Assert.Equal(new[] { key }, One(name));
    }

    [Theory]
    [InlineData("F1", 0x70)]
    [InlineData("F5", 0x74)]
    [InlineData("F12", 0x7B)]
    [InlineData("F24", 0x87)]
    public void The_function_keys_are_known(string name, int key)
    {
        Assert.Equal(new[] { key }, One(name));
    }

    [Theory]
    [InlineData("ctrl+s", new[] { 0x11, 0x53 })]
    [InlineData("alt+Tab", new[] { 0x12, 0x09 })]
    [InlineData("ctrl+shift+s", new[] { 0x11, 0x10, 0x53 })]
    [InlineData("ctrl+alt+Delete", new[] { 0x11, 0x12, 0x2E })]
    [InlineData("super+r", new[] { 0x5B, 0x52 })]
    [InlineData("alt+F4", new[] { 0x12, 0x73 })]
    public void A_combination_holds_its_keys_in_the_order_written(string text, int[] keys)
    {
        Assert.Equal(keys, One(text));
    }

    [Fact]
    public void Several_presses_come_separated_by_spaces()
    {
        int[][] presses = Presses("ctrl+a BackSpace");
        Assert.Equal(2, presses.Length);
        Assert.Equal(new[] { 0x11, 0x41 }, presses[0]);
        Assert.Equal(new[] { 0x08 }, presses[1]);
    }

    [Fact]
    public void Extra_spaces_between_presses_do_not_count()
    {
        int[][] presses = Presses("  Tab \t Tab\nReturn ");
        Assert.Equal(3, presses.Length);
        Assert.Equal(new[] { 0x09 }, presses[0]);
        Assert.Equal(new[] { 0x09 }, presses[1]);
        Assert.Equal(new[] { 0x0D }, presses[2]);
    }

    [Theory]
    [InlineData("ctrl+s", "CTRL+S")]
    [InlineData("ctrl+s", "Ctrl+S")]
    [InlineData("Return", "RETURN")]
    [InlineData("Return", "return")]
    [InlineData("Page_Down", "page_down")]
    [InlineData("Page_Down", "PAGE_DOWN")]
    [InlineData("BackSpace", "backspace")]
    [InlineData("F5", "f5")]
    [InlineData("super", "Super")]
    public void Upper_and_lower_case_mean_the_same_key(string one, string other)
    {
        Assert.Equal(One(one), One(other));
    }

    [Fact]
    public void A_capital_letter_is_the_letter_key_without_shift()
    {
        // "ctrl+C" from the brain means copy, not ctrl+shift+c.
        Assert.Equal(new[] { 0x41 }, One("A"));
        Assert.Equal(new[] { 0x11, 0x43 }, One("ctrl+C"));
    }

    [Fact]
    public void Ctrl_plus_plus_is_control_and_the_plus_sign()
    {
        // The plus sign sits on the = key and needs shift.
        Assert.Equal(new[] { 0x11, 0x10, 0xBB }, One("ctrl++"));
        Assert.Equal(new[] { 0x10, 0xBB }, One("+"));
    }

    [Theory]
    [InlineData("?", new[] { 0x10, 0xBF })]
    [InlineData("!", new[] { 0x10, 0x31 })]
    [InlineData("_", new[] { 0x10, 0xBD })]
    [InlineData("ctrl+?", new[] { 0x11, 0x10, 0xBF })]
    [InlineData("shift+?", new[] { 0x10, 0xBF })]
    public void A_sign_that_needs_shift_brings_shift_along(string text, int[] keys)
    {
        Assert.Equal(keys, One(text));
    }

    [Theory]
    [InlineData("/", new[] { 0xBF })]
    [InlineData("-", new[] { 0xBD })]
    [InlineData("=", new[] { 0xBB })]
    [InlineData("ctrl+-", new[] { 0x11, 0xBD })]
    [InlineData("ctrl+=", new[] { 0x11, 0xBB })]
    public void A_sign_on_a_key_of_its_own_needs_no_shift(string text, int[] keys)
    {
        Assert.Equal(keys, One(text));
    }

    [Fact]
    public void The_same_key_twice_in_a_combination_is_held_once()
    {
        Assert.Equal(new[] { 0x11, 0x53 }, One("ctrl+control+s"));
    }

    [Theory]
    [InlineData("Frobnicate", "Frobnicate")]
    [InlineData("ctrl+Frobnicate", "Frobnicate")]
    [InlineData("Tab Frobnicate", "Frobnicate")]
    [InlineData("F25", "F25")]
    [InlineData("F0", "F0")]
    [InlineData("KP_x", "KP_x")]
    [InlineData("ф", "ф")]
    public void An_unknown_name_gives_null_and_a_message_that_names_it(string text, string name)
    {
        List<int[]>? presses = Keys.Parse(text, out string problem);
        Assert.Null(presses);
        Assert.Contains("Unknown key name: " + name, problem);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void No_text_gives_null_and_says_that_no_key_was_named(string? text)
    {
        List<int[]>? presses = Keys.Parse(text, out string problem);
        Assert.Null(presses);
        Assert.Equal("No key was named.", problem);
    }

    [Theory]
    [InlineData("ctrl + s")]
    [InlineData("ctrl+ s")]
    [InlineData("ctrl +s")]
    [InlineData("ctrl+")]
    [InlineData("+s")]
    [InlineData("ctrl++s")]
    public void A_combination_with_a_gap_in_it_is_refused_instead_of_pressed_in_pieces(string text)
    {
        // Pressed in pieces, "ctrl + s" would type "+s" into the document instead of saving it.
        List<int[]>? presses = Keys.Parse(text, out string problem);
        Assert.Null(presses);
        Assert.Contains("without spaces", problem);
    }

    [Fact]
    public void Menu_is_the_key_that_opens_the_context_menu()
    {
        // The brain uses Linux names, where Menu is not Alt.
        Assert.Equal(new[] { 0x5D }, One("Menu"));
    }

    [Theory]
    [InlineData("Shift_L", 0x10)]
    [InlineData("Shift_R", 0x10)]
    [InlineData("Control_L", 0x11)]
    [InlineData("Control_R", 0x11)]
    [InlineData("Alt_L", 0x12)]
    [InlineData("Alt_R", 0x12)]
    [InlineData("Super_L", 0x5B)]
    [InlineData("Super_R", 0x5B)]
    public void The_left_and_right_names_of_a_modifier_are_one_key(string name, int key)
    {
        Assert.Equal(new[] { key }, One(name));
    }

    [Theory]
    [InlineData("shift")]
    [InlineData("ctrl")]
    [InlineData("alt")]
    [InlineData("super")]
    [InlineData("win")]
    [InlineData("cmd")]
    public void The_modifier_keys_are_told_apart_from_the_others(string name)
    {
        Assert.True(Keys.IsModifier(Assert.Single(One(name))));
        Assert.False(Keys.IsModifier(Assert.Single(One("a"))));
        Assert.False(Keys.IsModifier(Assert.Single(One("Return"))));
    }

    [Fact]
    public void The_arrow_and_editing_keys_are_flagged_as_extended()
    {
        foreach (string name in new[] { "Up", "Down", "Left", "Right", "Home", "End", "Page_Up", "Page_Down", "Insert", "Delete", "super" })
            Assert.True(Keys.IsExtended(Assert.Single(One(name))), name);
        foreach (string name in new[] { "a", "Return", "Tab", "space", "ctrl", "shift", "F5" })
            Assert.False(Keys.IsExtended(Assert.Single(One(name))), name);
    }
}
