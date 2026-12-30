using VoiceDesk.Local;

namespace VoiceDesk.Tests;

/// <summary>
/// The conversation the brain on this PC keeps, in the shape its model was trained on: the request,
/// a list of steps, and only the newest rounds with their pictures.
/// </summary>
public class LocalTalkTests
{
    private static Picture Pic(byte mark, int width = 1920, int height = 1080) => new(new[] { mark }, "image/jpeg", width, height);

    /// <summary>One round: the screen, then the model's action with the line that is left of it later.</summary>
    private static Talk Round(Talk talk, byte mark, string step) =>
        talk.Add(true, new[] { Part.Of(Pic(mark)) }).Add(false, new[] { Part.Of("raw " + step) }, step);

    /// <summary>The window as short text: P for the person, M for the model, #n for picture n.</summary>
    private static string Shown(Talk talk) => string.Join(" | ", talk.Lines.Select(line =>
        (line.Person ? "P:" : "M:") + string.Join(",", line.Parts.Select(p => p.Picture != null ? "#" + p.Picture.Bytes[0] : p.Text))));

    private static string Steps(Talk talk) => string.Join(" | ", talk.Steps);

    [Fact]
    public void Lines_are_kept_in_order_and_nothing_is_a_step_while_it_is_in_the_window()
    {
        Talk talk = Round(Round(Talk.Empty.Ask("open notepad"), 1, "click"), 2, "type");
        Assert.Equal("P:#1 | M:raw click | P:#2 | M:raw type", Shown(talk));
        Assert.Empty(talk.Steps);
        Assert.Equal("open notepad", talk.Request);
    }

    [Fact]
    public void Two_lines_in_a_row_from_the_same_side_become_one_and_keep_both_notes()
    {
        Talk talk = Talk.Empty
            .Add(true, new[] { Part.Of("first") }, "note one")
            .Add(true, new[] { Part.Of("second"), Part.Of(Pic(7)) }, "note two");
        Assert.Equal("P:first,second,#7", Shown(talk));
        Assert.Equal("note one note two", Assert.Single(talk.Lines).Note);
    }

    [Fact]
    public void A_line_without_a_note_does_not_wipe_the_note_of_the_line_it_joins()
    {
        Talk talk = Talk.Empty.Add(true, new[] { Part.Of("first") }, "note one").Add(true, new[] { Part.Of(Pic(7)) });
        Assert.Equal("note one", Assert.Single(talk.Lines).Note);
    }

    [Fact]
    public void Adding_gives_a_new_conversation_and_leaves_the_old_one_alone()
    {
        Talk before = Round(Round(Talk.Empty.Ask("open notepad"), 1, "click"), 2, "type");
        string was = Shown(before);

        Talk after = before.Add(true, new[] { Part.Of(Pic(3)) }).Fit(1, 30, 3000).Ask("something else");

        Assert.Equal(was, Shown(before));
        Assert.Empty(before.Steps);
        Assert.Equal("open notepad", before.Request);
        Assert.NotEqual(was, Shown(after));
    }

    [Fact]
    public void The_window_starts_at_the_older_of_the_two_newest_pictures_and_the_rest_becomes_steps()
    {
        Talk talk = Round(Round(Round(Talk.Empty.Ask("go"), 1, "click start"), 2, "type notepad"), 3, "press enter")
            .Add(true, new[] { Part.Of(Pic(4)) });

        Talk fit = talk.Fit(2, 30, 3000);

        Assert.Equal("P:#3 | M:raw press enter | P:#4", Shown(fit));
        Assert.Equal("click start | type notepad", Steps(fit));
        Assert.Equal("go", fit.Request);
    }

    [Theory]
    [InlineData(1, "P:#4", "click start | type notepad | press enter")]
    [InlineData(3, "P:#2 | M:raw type notepad | P:#3 | M:raw press enter | P:#4", "click start")]
    [InlineData(9, "P:#1 | M:raw click start | P:#2 | M:raw type notepad | P:#3 | M:raw press enter | P:#4", "")]
    public void The_number_of_pictures_kept_can_be_set(int keep, string window, string steps)
    {
        Talk talk = Round(Round(Round(Talk.Empty, 1, "click start"), 2, "type notepad"), 3, "press enter")
            .Add(true, new[] { Part.Of(Pic(4)) });
        Talk fit = talk.Fit(keep, 30, 3000);
        Assert.Equal(window, Shown(fit));
        Assert.Equal(steps, Steps(fit));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void With_no_pictures_kept_only_the_newest_line_of_the_person_stays_and_its_picture_goes(int keep)
    {
        Talk talk = Round(Talk.Empty, 1, "click start").Add(true, new[] { Part.Of("look"), Part.Of(Pic(2)) });
        Talk fit = talk.Fit(keep, 30, 3000);
        Assert.Equal("P:look", Shown(fit));
        Assert.Equal("click start", Steps(fit));
        Assert.Equal((0, 0), fit.NewestPicture);
    }

    [Fact]
    public void Two_pictures_in_one_line_both_count()
    {
        Talk talk = Round(Talk.Empty, 1, "take a shot").Add(true, new[] { Part.Of(Pic(2)), Part.Of(Pic(3)) });
        Talk fit = talk.Fit(2, 30, 3000);
        Assert.Equal("P:#2,#3", Shown(fit));
        Assert.Equal("take a shot", Steps(fit));
    }

    [Fact]
    public void A_picture_too_many_inside_the_first_line_of_the_window_is_taken_out()
    {
        Talk talk = Talk.Empty.Add(true, new[] { Part.Of(Pic(1)), Part.Of("then"), Part.Of(Pic(2)) })
            .Add(false, new[] { Part.Of("raw") }, "click").Add(true, new[] { Part.Of(Pic(3)) });
        Assert.Equal("P:then,#2 | M:raw | P:#3", Shown(talk.Fit(2, 30, 3000)));
    }

    [Fact]
    public void A_line_without_a_note_leaves_no_step()
    {
        Talk talk = Talk.Empty.Add(true, new[] { Part.Of(Pic(1)) }).Add(false, new[] { Part.Of("raw") })
            .Add(true, new[] { Part.Of(Pic(2)) }).Add(false, new[] { Part.Of("raw") }, "second")
            .Add(true, new[] { Part.Of(Pic(3)) }).Add(false, new[] { Part.Of("raw") }, "third")
            .Add(true, new[] { Part.Of(Pic(4)) });
        Assert.Equal("second", Steps(talk.Fit(2, 30, 3000)));
    }

    [Fact]
    public void What_the_person_said_and_what_failed_stay_as_steps_in_the_order_they_happened()
    {
        Talk talk = Talk.Empty.Ask("send the mail")
            .Add(true, new[] { Part.Of(Pic(1)) })
            .Add(false, new[] { Part.Of("raw") }, "Asked the person: \"Send it now?\"", asks: true)
            .Add(true, new[] { Part.Of("The person answered: \"yes\""), Part.Of(Pic(2)) }, "The person answered: \"yes\"")
            .Add(false, new[] { Part.Of("raw") }, "Click Send.")
            .Add(true, new[] { Part.Of("The action left_click failed: no window"), Part.Of(Pic(3)) }, "The action left_click failed: no window")
            .Add(false, new[] { Part.Of("raw") }, "Click Send again.")
            .Add(true, new[] { Part.Of(Pic(4)) });

        Talk fit = talk.Fit(1, 30, 3000);

        Assert.Equal("Asked the person: \"Send it now?\" | The person answered: \"yes\" | Click Send. | The action left_click failed: no window | Click Send again.", Steps(fit));
    }

    [Fact]
    public void The_oldest_steps_go_when_there_are_too_many()
    {
        Talk talk = Talk.Empty;
        for (byte i = 1; i <= 6; i++) talk = Round(talk, i, "step " + i);
        talk = talk.Add(true, new[] { Part.Of(Pic(7)) });

        Assert.Equal("step 3 | step 4 | step 5", Steps(talk.Fit(2, 3, 3000)));
        Assert.Equal("", Steps(talk.Fit(2, 0, 3000)));
    }

    [Fact]
    public void The_oldest_steps_go_when_they_are_too_long()
    {
        Talk talk = Talk.Empty;
        for (byte i = 1; i <= 6; i++) talk = Round(talk, i, new string((char)('a' + i), 100));
        talk = talk.Add(true, new[] { Part.Of(Pic(7)) });

        Talk fit = talk.Fit(2, 30, 250);

        Assert.Equal(2, fit.Steps.Count);
        Assert.StartsWith("eee", fit.Steps[0]);
        Assert.StartsWith("fff", fit.Steps[1]);
    }

    [Fact]
    public void The_window_is_never_cut_by_the_limits_of_the_steps()
    {
        string huge = new string('x', 50_000);
        Talk fit = Round(Talk.Empty, 1, "old").Add(true, new[] { Part.Of(huge), Part.Of(Pic(2)) }).Fit(2, 0, 0);
        Assert.Equal("P:#1 | M:raw old | P:" + huge + ",#2", Shown(fit));
    }

    [Fact]
    public void Rounds_without_any_picture_do_not_pile_up_in_the_window()
    {
        Talk talk = Talk.Empty;
        for (int i = 1; i <= 6; i++)
            talk = talk.Add(true, new[] { Part.Of("p" + i) }).Add(false, new[] { Part.Of("m" + i) }, "step " + i);
        talk = talk.Add(true, new[] { Part.Of("p7") });

        Talk fit = talk.Fit(2, 30, 3000);

        Assert.Equal("P:p5 | M:m5 | P:p6 | M:m6 | P:p7", Shown(fit));
        Assert.Equal("step 1 | step 2 | step 3 | step 4", Steps(fit));
        Assert.True(fit.Lines[0].Person);
    }

    [Fact]
    public void The_first_request_is_not_a_step_while_it_is_the_request()
    {
        Talk talk = Round(Talk.Empty.Ask("open notepad"), 1, "click").Add(true, new[] { Part.Of(Pic(2)) }).Fit(1, 30, 3000);
        Assert.Equal("open notepad", talk.Request);
        Assert.Equal("click", Steps(talk));
    }

    [Fact]
    public void A_new_request_is_the_request_and_the_ones_before_it_are_kept_beside_it_not_among_the_steps()
    {
        Talk talk = Round(Talk.Empty.Ask("open notepad"), 1, "click").Add(true, new[] { Part.Of(Pic(2)) }).Fit(1, 30, 3000);

        Talk second = talk.Ask("yes");

        Assert.Equal("yes", second.Request);
        Assert.Equal(new[] { "open notepad", "yes" }, second.Requests);
        Assert.Equal("click", Steps(second));
    }

    [Fact]
    public void The_limits_of_the_steps_never_cost_a_request()
    {
        Talk talk = Talk.Empty.Ask("open notepad");
        for (byte i = 1; i <= 6; i++) talk = Round(talk, i, "step " + i);
        talk = talk.Ask("yes").Add(true, new[] { Part.Of(Pic(7)) });

        Talk fit = talk.Fit(2, 0, 0);

        Assert.Empty(fit.Steps);
        Assert.Equal(new[] { "open notepad", "yes" }, fit.Requests);
    }

    [Fact]
    public void Only_the_last_few_requests_are_kept()
    {
        Talk talk = Talk.Empty;
        for (int i = 1; i <= 6; i++) talk = talk.Ask("request " + i);

        Assert.Equal(Talk.MostRequests, talk.Requests.Count);
        Assert.Equal(new[] { "request 3", "request 4", "request 5", "request 6" }, talk.Requests);
        Assert.Equal("request 6", talk.Request);
        Assert.Empty(Talk.Empty.Requests);
        Assert.Null(Talk.Empty.Request);
    }

    [Fact]
    public void A_question_of_the_model_waits_until_the_person_has_spoken()
    {
        Talk asked = Talk.Empty.Ask("send it").Add(true, new[] { Part.Of(Pic(1)) })
            .Add(false, new[] { Part.Of("raw") }, "Asked the person: \"Now?\"", asks: true);
        Assert.True(asked.Waits);

        Assert.False(asked.Add(true, new[] { Part.Of("yes") }).Waits);
        Assert.False(Talk.Empty.Waits);
        Assert.False(Round(Talk.Empty, 1, "click").Waits);
    }

    [Fact]
    public void The_newest_picture_gives_the_size_the_model_points_in()
    {
        Assert.Equal((0, 0), Talk.Empty.NewestPicture);
        Talk talk = Talk.Empty.Add(true, new[] { Part.Of(Pic(1, 1920, 1080)), Part.Of("then"), Part.Of(Pic(2, 1280, 720)) });
        Assert.Equal((1280, 720), talk.NewestPicture);
    }

    [Fact]
    public void An_empty_conversation_fits_as_it_is()
    {
        Talk fit = Talk.Empty.Fit(2, 30, 3000);
        Assert.Empty(fit.Lines);
        Assert.Empty(fit.Steps);
        Assert.Null(fit.Request);
    }
}
