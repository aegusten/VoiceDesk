using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// What happens to a text before the natural voice speaks it: cut into sentences, given a language, marked with stress.
public class SpokenTextTests
{
    private static string[] Cut(string text) => Sentences.Split(text).Select(s => s.Text).ToArray();

    // ---- Sentences ----

    [Theory]
    [InlineData("Done.", "Done.")]
    [InlineData("No sign at the end", "No sign at the end")]
    [InlineData("Done. What next? Go!", "Done.|What next?|Go!")]
    [InlineData("Готово. Что дальше?", "Готово.|Что дальше?")]
    [InlineData("Wait... Now it works.", "Wait...|Now it works.")]
    [InlineData("Wait… Now it works.", "Wait…|Now it works.")]
    [InlineData("What?! Really.", "What?!|Really.")]
    [InlineData("He said \"Go.\" Then he left.", "He said \"Go.\"|Then he left.")]
    [InlineData("(It is open.) Look.", "(It is open.)|Look.")]
    [InlineData("First line\nSecond line", "First line|Second line")]
    [InlineData("One.\r\n\r\nTwo.", "One.|Two.")]
    [InlineData("  Two   gaps.   Here.  ", "Two gaps.|Here.")]
    public void A_text_is_cut_after_each_sentence(string text, string expected) =>
        Assert.Equal(expected.Split('|'), Cut(text));

    [Theory]
    [InlineData("Pi is 3.14 today.")]
    [InlineData("Open notes.txt now.")]
    [InlineData("Go to example.com/a?b=c now.")]
    [InlineData("Ask Mr. Smith.")]
    [InlineData("Use a browser, e.g. Edge.")]
    [InlineData("Это т.е. Блокнот.")]
    [InlineData("Книга А. С. Пушкина.")]
    [InlineData("The Save as... window is open.")]
    [InlineData("1. Open Notepad.")]
    public void A_dot_that_ends_no_sentence_does_not_cut(string text) => Assert.Equal(new[] { text }, Cut(text));

    [Fact]
    public void A_number_at_the_end_of_a_sentence_still_ends_it() =>
        Assert.Equal(new[] { "It is 2024.", "Then go." }, Cut("It is 2024. Then go."));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \n ")]
    [InlineData("... !")]
    [InlineData("👍")]
    public void What_holds_no_letter_or_digit_is_no_sentence(string? text) => Assert.Empty(Cut(text!));

    [Fact]
    public void A_very_long_sentence_is_cut_at_a_gap_and_loses_no_word()
    {
        string text = string.Join(" ", Enumerable.Range(1, 300).Select(i => "word" + i)) + ".";
        string[] cut = Cut(text);
        Assert.True(cut.Length > 1);
        Assert.All(cut, piece => Assert.InRange(piece.Length, 1, Sentences.Longest));
        Assert.Equal(text, string.Join(" ", cut));
    }

    [Fact]
    public void A_long_sentence_is_cut_after_a_comma_when_there_is_one()
    {
        string first = string.Join(" ", Enumerable.Repeat("word", 40)) + ",";
        string[] cut = Cut(first + " " + string.Join(" ", Enumerable.Repeat("more", 30)) + ".");
        Assert.Equal(first, cut[0]);
    }

    [Fact]
    public void A_text_without_gaps_is_cut_without_splitting_a_letter_pair()
    {
        string text = "a" + string.Concat(Enumerable.Repeat("\U0001D400", 130)) + "b";
        string[] cut = Cut(text);
        Assert.Equal(text, string.Concat(cut));
        Assert.All(cut, piece => Assert.False(char.IsLowSurrogate(piece[0])));
    }

    [Fact]
    public void No_text_at_all_makes_the_cutter_fail_or_lose_a_letter()
    {
        const string signs = "aB1яЯ.!?…,:;\"»)(' \t\n\r\u00A0\u2028\u0301\uD835\uDC00\0";
        var random = new Random(1);
        for (int round = 0; round < 5000; round++)
        {
            string text = new(Enumerable.Range(0, random.Next(0, 700)).Select(_ => signs[random.Next(signs.Length)]).ToArray());
            string[] cut = Cut(text);
            Assert.All(cut, piece => Assert.InRange(piece.Length, 1, Sentences.Longest));
            Assert.Equal(text.Where(char.IsLetterOrDigit), cut.SelectMany(piece => piece).Where(char.IsLetterOrDigit));
        }
    }

    // ---- Language ----

    [Fact]
    public void Each_sentence_gets_its_language_by_its_letters() =>
        Assert.Equal(new[] { ("Готово.", "ru"), ("Open Notepad.", "en"), ("Открой Word.", "ru") },
            Sentences.Split("Готово. Open Notepad. Открой Word.").Select(s => (s.Text, s.Language)));

    [Fact]
    public void A_sentence_of_digits_takes_the_language_of_the_whole_text()
    {
        Assert.Equal(new[] { "ru", "ru" }, Sentences.Split("Сколько будет? 42.").Select(s => s.Language));
        Assert.Equal(new[] { "en", "en" }, Sentences.Split("How much? 42.").Select(s => s.Language));
    }

    // ---- Stress ----

    [Theory]
    [InlineData("готово", "гото\u0301во")]
    [InlineData("Готово!", "Гото\u0301во!")]
    [InlineData("ГОТОВО", "ГОТО\u0301ВО")]
    [InlineData("Файл готово-готово, да.", "Файл гото\u0301во-гото\u0301во, да.")]
    public void A_known_word_gets_its_stress_and_keeps_its_letters(string text, string expected) =>
        Assert.Equal(expected, new RussianStress(["гото\u0301во"]).Mark(text));

    [Theory]
    [InlineData("наготове готовое неготово")]
    [InlineData("го\u0301тово")]
    [InlineData("Ready, Excel 42.")]
    [InlineData("")]
    public void Other_words_and_marked_words_stay_as_they_are(string text) =>
        Assert.Equal(text, new RussianStress(["гото\u0301во"]).Mark(text));

    [Fact]
    public void The_later_word_wins_so_a_person_can_correct_the_table() =>
        Assert.Equal("катало\u0301г", new RussianStress(["ката\u0301лог", "катало\u0301г"]).Mark("каталог"));

    [Theory]
    [InlineData("готово")]
    [InlineData("го\u0301то\u0301во")]
    [InlineData("гот\u0301ово")]
    [InlineData("\u0301готово")]
    [InlineData("всё гото\u0301во")]
    [InlineData("")]
    public void A_wrong_entry_in_a_word_list_is_left_out(string entry)
    {
        var stress = new RussianStress([entry, "катало\u0301г"]);
        Assert.Equal("готово катало\u0301г", stress.Mark("готово каталог"));
    }
}
