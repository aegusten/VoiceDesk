using System.Text.Json;
using VoiceDesk.Core;

namespace VoiceDesk.Tests;

/// <summary>The lock that keeps VoiceDesk from typing into a password box, whatever the brain asks for.</summary>
public class PasswordLockTests
{
    private readonly FakeHands _hands = new();
    private readonly FakeScreen _screen = new();
    private readonly Options _options = new();
    private readonly Operator _operator;

    private bool _inPasswordBox;
    private int _asked;

    public PasswordLockTests()
    {
        _operator = new Operator(_screen, _hands, _options, sleep: (_, _) => { },
            passwordBox: () => { _asked++; return _inPasswordBox; });
    }

    private ActionResult Do(string action, string text) =>
        _operator.Do(action, Json.In($$"""{"text": {{JsonSerializer.Serialize(text)}}}"""), CancellationToken.None);

    private void Refused(ActionResult result)
    {
        Assert.True(result.Failed);
        Assert.Equal(Texts.PasswordBox, result.Text);
        Assert.Null(result.Picture);
        Assert.Empty(_hands.Log);
        Assert.False(_operator.Changed);
    }

    [Fact]
    public void Type_in_a_password_box_types_nothing_and_says_why()
    {
        _inPasswordBox = true;

        Refused(Do("type", "made-up-secret"));
    }

    [Fact]
    public void Type_anywhere_else_goes_through()
    {
        ActionResult result = Do("type", "hello");

        Assert.False(result.Failed, result.Text);
        Assert.Contains("type hello", _hands.Log);
    }

    [Fact]
    public void The_box_is_looked_at_anew_for_every_action()
    {
        Assert.False(Do("type", "one").Failed);

        _inPasswordBox = true;
        Assert.True(Do("type", "two").Failed);

        _inPasswordBox = false;
        Assert.False(Do("type", "three").Failed);

        Assert.Equal(3, _asked);
        Assert.DoesNotContain("type two", _hands.Log);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("shift+a")]
    [InlineData("5")]
    [InlineData("space")]
    [InlineData("ctrl+v")]
    [InlineData("shift+Insert")]
    [InlineData("Tab a")]
    public void Keys_that_put_text_in_are_refused_in_a_password_box(string keys)
    {
        _inPasswordBox = true;

        Refused(Do("key", keys));
    }

    [Theory]
    [InlineData("Return")]
    [InlineData("Tab")]
    [InlineData("Escape")]
    [InlineData("BackSpace")]
    [InlineData("Delete")]
    [InlineData("Left")]
    [InlineData("ctrl+a")]
    [InlineData("alt+F4")]
    public void Keys_that_put_no_text_in_still_work_in_a_password_box(string keys)
    {
        _inPasswordBox = true;

        ActionResult result = Do("key", keys);

        Assert.False(result.Failed, result.Text);
        Assert.NotEmpty(_hands.Log);
    }

    [Fact]
    public void A_held_letter_is_refused_in_a_password_box()
    {
        _inPasswordBox = true;

        ActionResult result = _operator.Do("hold_key", Json.In("""{"text": "a", "duration": 1}"""), CancellationToken.None);

        Refused(result);
    }

    [Fact]
    public void Keys_that_put_text_in_work_outside_a_password_box()
    {
        Assert.False(Do("key", "a").Failed);
        Assert.False(Do("key", "ctrl+v").Failed);
    }

    [Fact]
    public void An_action_that_types_nothing_does_not_ask_about_the_box()
    {
        _operator.Do("left_click", Json.In("""{"coordinate": [10, 10]}"""), CancellationToken.None);
        _operator.Do("wait", Json.In("""{"duration": 1}"""), CancellationToken.None);

        Assert.Equal(0, _asked);
    }

    [Fact]
    public void A_check_that_breaks_does_not_block_typing()
    {
        var broken = new Operator(_screen, _hands, _options, sleep: (_, _) => { },
            passwordBox: () => throw new InvalidOperationException("the box could not be read"));

        ActionResult result = broken.Do("type", Json.In("""{"text": "hello"}"""), CancellationToken.None);

        Assert.False(result.Failed, result.Text);
        Assert.Contains("type hello", _hands.Log);
    }

    [Fact]
    public void Without_a_check_typing_works_as_before()
    {
        var plain = new Operator(_screen, _hands, _options, sleep: (_, _) => { });

        Assert.False(plain.Do("type", Json.In("""{"text": "hello"}"""), CancellationToken.None).Failed);
    }
}
