namespace VoiceDesk.Tests;

// The rules behind the watch on the person. Plain run: nothing here touches Windows.

public class PrivacyTests
{
    private static readonly string[] Words = { "Payroll", "Bank" };

    [Fact]
    public void A_word_inside_a_title_is_found()
    {
        Assert.Equal("Payroll", Privacy.Find(new[] { "Notepad", "Payroll - Company A" }, Words));
        Assert.Equal("Bank", Privacy.Find(new[] { "Report for Bank, March - Excel" }, Words));
    }

    [Fact]
    public void No_word_in_any_title_gives_null()
    {
        Assert.Null(Privacy.Find(new[] { "Notepad", "Inbox - Outlook", "SQL", "Account" }, Words));
    }

    [Fact]
    public void Case_does_not_matter()
    {
        Assert.Equal("Payroll", Privacy.Find(new[] { "payroll 5.2" }, Words));
        Assert.Equal("Bank", Privacy.Find(new[] { "BANK recon.xlsx" }, Words));
        Assert.Equal("bank", Privacy.Find(new[] { "Bank recon.xlsx" }, new[] { "bank" }));
    }

    [Fact]
    public void Case_does_not_matter_in_other_alphabets()
    {
        Assert.Equal("зарплата", Privacy.Find(new[] { "Зарплата 2026.xlsx" }, new[] { "зарплата" }));
    }

    [Fact]
    public void The_first_word_of_the_list_wins_whatever_the_order_of_the_windows()
    {
        Assert.Equal("Payroll", Privacy.Find(new[] { "Bank.xlsx", "Payroll" }, Words));
        Assert.Equal("Bank", Privacy.Find(new[] { "Bank.xlsx", "Payroll" }, new[] { "Bank", "Payroll" }));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t  ")]
    [InlineData(null)]
    public void An_empty_word_is_skipped_because_it_would_sit_inside_every_title(string? word)
    {
        Assert.Null(Privacy.Find(new[] { "Any title here", "" }, new[] { word! }));
    }

    [Fact]
    public void A_real_word_after_empty_ones_is_still_found()
    {
        Assert.Equal("Bank", Privacy.Find(new[] { "Bank.xlsx" }, new[] { "", " ", null!, "Bank" }));
    }

    [Fact]
    public void Spaces_around_a_word_do_not_hide_it()
    {
        Assert.Equal("Bank", Privacy.Find(new[] { "Bank" }, new[] { "  Bank " }));
    }

    [Fact]
    public void No_titles_or_no_words_give_null()
    {
        Assert.Null(Privacy.Find(Array.Empty<string>(), Words));
        Assert.Null(Privacy.Find(new[] { "Payroll" }, Array.Empty<string>()));
    }

    [Fact]
    public void A_title_that_is_null_or_empty_is_skipped()
    {
        Assert.Equal("Bank", Privacy.Find(new[] { null!, "", "Bank" }, Words));
        Assert.Null(Privacy.Find(new[] { null!, "" }, Words));
    }

    [Fact]
    public void A_missing_list_is_refused_so_the_check_cannot_pass_by_mistake()
    {
        Assert.Throws<ArgumentNullException>(() => Privacy.Find(null!, Words));
        Assert.Throws<ArgumentNullException>(() => Privacy.Find(new[] { "Bank" }, null!));
    }

    [Fact]
    public void Signs_in_a_word_are_plain_text_not_a_pattern()
    {
        Assert.Null(Privacy.Find(new[] { "Notepad" }, new[] { ".*" }));
        Assert.Equal("50% [draft] (v2)", Privacy.Find(new[] { "Budget 50% [draft] (v2).xlsx" }, new[] { "50% [draft] (v2)" }));
    }

    [Fact]
    public void A_word_at_the_very_end_of_a_long_list_of_long_titles_is_found()
    {
        var titles = Enumerable.Range(0, 5000).Select(i => new string('x', 200) + i).ToList();
        titles.Add(new string('y', 100_000) + "bank");
        Assert.Equal("Bank", Privacy.Find(titles, Words));
    }
}

public class PersonWatchTests
{
    private const PersonInput Move = PersonInput.Move, Button = PersonInput.Button, Key = PersonInput.Key;

    /// <summary>A watch that saw these mouse spots, each as (x, y, tick).</summary>
    private static PersonWatch After(params (int X, int Y, long Tick)[] spots)
    {
        var watch = new PersonWatch();
        foreach (var (x, y, tick) in spots) watch.Saw(Move, x, y, tick);
        return watch;
    }

    [Fact]
    public void Nothing_seen_means_not_active()
    {
        Assert.False(new PersonWatch().Active);
    }

    [Theory]
    [InlineData(PersonInput.Button)]
    [InlineData(PersonInput.Wheel)]
    [InlineData(PersonInput.Key)]
    public void A_button_a_wheel_turn_or_a_key_counts_at_once(PersonInput kind)
    {
        var watch = new PersonWatch();
        watch.Saw(kind, 5, 5, 1000);
        Assert.True(watch.Active);
    }

    [Fact]
    public void An_unknown_kind_counts_to_stay_on_the_safe_side()
    {
        var watch = new PersonWatch();
        watch.Saw((PersonInput)99, 0, 0, 1000);
        Assert.True(watch.Active);
    }

    [Fact]
    public void One_mouse_spot_alone_never_counts_wherever_it_is()
    {
        // The first spot has no earlier one to measure from. It must not be measured from 0,0.
        Assert.False(After((900, 900, 1000)).Active);
    }

    [Fact]
    public void Ten_pixels_of_movement_do_not_count()
    {
        Assert.False(After((100, 100, 1000), (110, 100, 1050)).Active);
    }

    [Fact]
    public void Thirty_pixels_within_half_a_second_count()
    {
        Assert.True(After((100, 100, 1000), (130, 100, 1400)).Active);
    }

    [Fact]
    public void Thirty_pixels_spread_over_two_seconds_do_not_count()
    {
        var creeping = Enumerable.Range(0, 31).Select(i => (100 + i, 100, 1000L + i * 66)).ToArray();
        Assert.False(After(creeping).Active);

        Assert.False(After((100, 100, 1000), (110, 100, 1700), (120, 100, 2400), (130, 100, 3100)).Active);
    }

    [Fact]
    public void Quick_small_steps_add_up()
    {
        var steps = Enumerable.Range(0, 11).Select(i => (100 + i * 3, 100, 1000L + i * 20)).ToArray();
        Assert.True(After(steps).Active);
    }

    [Fact]
    public void Shaking_in_place_does_not_count_however_long_it_goes_on()
    {
        var shaking = Enumerable.Range(0, 200).Select(i => (i % 2 == 0 ? 97 : 103, 100, 1000L + i * 10)).ToArray();
        Assert.False(After(shaking).Active);
    }

    [Theory]
    [InlineData(25, 0, false)]
    [InlineData(26, 0, true)]
    [InlineData(0, -25, false)]
    [InlineData(0, -26, true)]
    [InlineData(15, 20, false)] // exactly 25 on the slant
    [InlineData(16, 20, true)]
    [InlineData(-17, 18, false)]
    [InlineData(-18, -18, true)]
    public void More_than_25_pixels_is_a_move_and_25_is_still_a_bump(int dx, int dy, bool counts)
    {
        Assert.Equal(counts, After((500, 500, 1000), (500 + dx, 500 + dy, 1100)).Active);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void The_half_second_ends_after_500_ms(int gapMs, bool counts)
    {
        Assert.Equal(counts, After((100, 100, 1000), (130, 100, 1000 + gapMs)).Active);
    }

    [Fact]
    public void Travel_is_measured_between_any_two_spots_of_the_half_second()
    {
        // 30 pixels from the second spot, but only 10 from the first.
        Assert.True(After((100, 100, 1000), (80, 100, 1100), (110, 100, 1200)).Active);
    }

    [Fact]
    public void A_quick_move_right_after_a_slow_one_counts()
    {
        // 27 pixels within 120 ms. The first spot is too old by then, and must not hide that.
        Assert.True(After((100, 100, 1000), (101, 100, 1400), (114, 100, 1450), (128, 100, 1520)).Active);
    }

    [Theory]
    [InlineData(-1900, 50, -1930, 50, true)] // a screen to the left of the main one
    [InlineData(int.MinValue, 0, int.MaxValue, 0, true)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue - 10, int.MaxValue, false)]
    public void Spots_far_from_zero_are_measured_right(int x0, int y0, int x1, int y1, bool counts)
    {
        Assert.Equal(counts, After((x0, y0, 1000), (x1, y1, 1100)).Active);
    }

    [Fact]
    public void Active_stays_on_until_Arm()
    {
        var watch = new PersonWatch();
        watch.Saw(Key, 0, 0, 1000);
        watch.Saw(Move, 100, 100, 5000);
        watch.Saw(Move, 101, 100, 9000);
        Assert.True(watch.Active);
    }

    [Fact]
    public void Arm_forgets_earlier_activity()
    {
        var watch = new PersonWatch();
        watch.Saw(Key, 0, 0, 1000);
        watch.Arm(2000);
        Assert.False(watch.Active);
    }

    [Fact]
    public void Arm_forgets_where_the_mouse_was()
    {
        var watch = After((100, 100, 1000));
        watch.Arm(1100);

        watch.Saw(Move, 140, 100, 1200);
        Assert.False(watch.Active);

        watch.Saw(Move, 170, 100, 1250);
        Assert.True(watch.Active);
    }

    [Fact]
    public void Input_from_before_Arm_that_arrives_late_does_not_count()
    {
        var watch = new PersonWatch();
        watch.Arm(2000);

        watch.Saw(Key, 0, 0, 1990);
        watch.Saw(Button, 0, 0, 2000); // the same tick as Arm may still be the key press that started the task
        Assert.False(watch.Active);

        watch.Saw(Key, 0, 0, 2001);
        Assert.True(watch.Active);
    }

    [Fact]
    public void A_late_mouse_spot_from_before_Arm_is_not_a_starting_point()
    {
        var watch = new PersonWatch();
        watch.Arm(2000);
        watch.Saw(Move, 100, 100, 1995);
        watch.Saw(Move, 140, 100, 2010);
        Assert.False(watch.Active);
    }

    [Fact]
    public void The_quiet_time_runs_from_the_last_touch()
    {
        var watch = new PersonWatch();
        watch.Saw(Key, 0, 0, 1000);
        Assert.Equal(1000, watch.LastTouchMs);
        Assert.Equal(400, watch.StillFor(1400));
    }

    [Fact]
    public void A_bump_that_does_not_count_still_restarts_the_quiet_time()
    {
        var watch = After((100, 100, 1000), (102, 100, 3000));
        Assert.False(watch.Active);
        Assert.Equal(3000, watch.LastTouchMs);
        Assert.Equal(100, watch.StillFor(3100));
    }

    [Fact]
    public void Arm_leaves_the_quiet_time_alone()
    {
        // Arm must not make the person look still: a wait that follows an Arm would end at once.
        var watch = new PersonWatch();
        watch.Saw(Key, 0, 0, 1000);
        watch.Arm(1200);
        Assert.Equal(1000, watch.LastTouchMs);
        Assert.Equal(500, watch.StillFor(1500));
    }

    [Fact]
    public void Late_input_from_before_Arm_still_restarts_the_quiet_time()
    {
        var watch = new PersonWatch();
        watch.Arm(2000);
        watch.Saw(Key, 0, 0, 1990);
        Assert.False(watch.Active);
        Assert.Equal(10, watch.StillFor(2000));
    }

    [Fact]
    public void With_no_input_ever_the_person_has_always_been_still()
    {
        var watch = new PersonWatch();
        Assert.Null(watch.LastTouchMs);
        Assert.Equal(long.MaxValue, watch.StillFor(5000));

        watch.Arm(6000);
        Assert.Equal(long.MaxValue, watch.StillFor(6001));
    }

    [Fact]
    public void An_older_touch_that_arrives_late_does_not_move_the_last_touch_back()
    {
        var watch = new PersonWatch();
        watch.Saw(Key, 0, 0, 2000);
        watch.Saw(Key, 0, 0, 1500);
        Assert.Equal(2000, watch.LastTouchMs);
    }

    [Fact]
    public void A_clock_behind_the_last_touch_gives_zero_not_a_negative_time()
    {
        var watch = new PersonWatch();
        watch.Saw(Key, 0, 0, 2000);
        Assert.Equal(0, watch.StillFor(1900));
    }

    [Fact]
    public void Twenty_thousand_tiny_moves_do_not_count()
    {
        var watch = new PersonWatch();
        for (int i = 0; i < 20_000; i++) watch.Saw(Move, 100 + i % 2, 100, 1000 + i);
        Assert.False(watch.Active);
        Assert.Equal(20_999, watch.LastTouchMs);
    }
}

public class TalkKeyTests
{
    [Fact]
    public void The_first_down_starts_the_talk()
    {
        Assert.True(new TalkKey().Down(1000));
    }

    [Fact]
    public void The_downs_a_held_key_repeats_are_ignored()
    {
        var key = new TalkKey();
        Assert.True(key.Down(1000));
        Assert.False(key.Down(1250));
        Assert.False(key.Down(1280));
    }

    [Fact]
    public void A_short_press_is_a_tap()
    {
        var key = new TalkKey();
        key.Down(1000);
        Assert.Equal(TalkEnd.Tap, key.Up(1100, out long held));
        Assert.Equal(100, held);
    }

    [Fact]
    public void A_hold_is_a_talk_and_gives_how_long_it_was()
    {
        var key = new TalkKey();
        key.Down(1000);
        Assert.Equal(TalkEnd.Talked, key.Up(1600, out long held));
        Assert.Equal(600, held);
    }

    [Theory]
    [InlineData(0, TalkEnd.Tap)]
    [InlineData(349, TalkEnd.Tap)]
    [InlineData(350, TalkEnd.Talked)]
    [InlineData(351, TalkEnd.Talked)]
    [InlineData(86_400_000, TalkEnd.Talked)]
    public void A_press_shorter_than_350_ms_is_a_tap(long heldFor, TalkEnd end)
    {
        var key = new TalkKey();
        key.Down(1000);
        Assert.Equal(end, key.Up(1000 + heldFor, out long held));
        Assert.Equal(heldFor, held);
    }

    [Fact]
    public void Repeated_downs_do_not_restart_the_hold()
    {
        // Counted from the last repeat this would be 100 ms, a tap, and the talk would be thrown away.
        var key = new TalkKey();
        key.Down(1000);
        key.Down(1250);
        key.Down(1300);
        Assert.Equal(TalkEnd.Talked, key.Up(1400, out long held));
        Assert.Equal(400, held);
    }

    [Fact]
    public void After_the_key_is_let_go_the_next_down_is_a_first_down_again()
    {
        var key = new TalkKey();
        key.Down(1000);
        key.Up(1100, out _);
        Assert.True(key.Down(2000));
        Assert.Equal(TalkEnd.Talked, key.Up(2400, out long held));
        Assert.Equal(400, held);
    }

    [Fact]
    public void An_up_without_a_down_ends_nothing()
    {
        // The key may already be down when the watch starts.
        Assert.Equal(TalkEnd.None, new TalkKey().Up(1000, out long held));
        Assert.Equal(0, held);
    }

    [Fact]
    public void A_second_up_ends_nothing()
    {
        var key = new TalkKey();
        key.Down(1000);
        Assert.Equal(TalkEnd.Tap, key.Up(1100, out _));
        Assert.Equal(TalkEnd.None, key.Up(1150, out long held));
        Assert.Equal(0, held);
    }

    [Fact]
    public void A_clock_that_reads_earlier_at_the_up_gives_a_tap_of_zero_ms()
    {
        var key = new TalkKey();
        key.Down(1000);
        Assert.Equal(TalkEnd.Tap, key.Up(900, out long held));
        Assert.Equal(0, held);
    }
}
