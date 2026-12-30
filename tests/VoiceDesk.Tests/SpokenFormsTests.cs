using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

// What the natural voice is given instead of forms it reads wrong: long numbers, percent, money, file endings and keys.
public class SpokenFormsTests
{
    [Theory]
    [InlineData("It costs 1,250 dollars.", "It costs one thousand two hundred fifty dollars.")]
    [InlineData("It costs 1250.", "It costs one thousand two hundred fifty.")]
    [InlineData("The total is 48,930.", "The total is forty-eight thousand nine hundred thirty.")]
    [InlineData("100 or 999 or 1000000", "one hundred or nine hundred ninety-nine or one million")]
    [InlineData("In 2024, 312 files", "In two thousand twenty-four, three hundred twelve files")]
    [InlineData("1,250.75 now", "one thousand two hundred fifty point 7 5 now")]
    [InlineData("999999999999", "nine hundred ninety-nine billion nine hundred ninety-nine million nine hundred ninety-nine thousand nine hundred ninety-nine")]
    public void Long_English_numbers_become_words(string text, string expected) => Assert.Equal(expected, SpokenForms.For(text, "en"));

    [Theory]
    [InlineData("Это стоит 1250 рублей.", "Это стоит тысяча двести пятьдесят рублей.")]
    [InlineData("Это стоит 1 250 рублей.", "Это стоит тысяча двести пятьдесят рублей.")]
    [InlineData("Всего 348.", "Всего триста сорок восемь.")]
    [InlineData("2024", "две тысячи двадцать четыре")]
    [InlineData("21000 и 5000", "двадцать одна тысяча и пять тысяч")]
    [InlineData("11000 и 113", "одиннадцать тысяч и сто тринадцать")]
    [InlineData("1000000 и 2000000 и 5000001", "один миллион и два миллиона и пять миллионов один")]
    [InlineData("3000000000", "три миллиарда")]
    [InlineData("1250,5 тонны", "тысяча двести пятьдесят запятая 5 тонны")]
    public void Long_Russian_numbers_become_words(string text, string expected) => Assert.Equal(expected, SpokenForms.For(text, "ru"));

    [Theory]
    [InlineData("There are 27 files and 3 folders.")]
    [InlineData("Pi is 3.14 at 15:30 on 12/03/2024.")]
    [InlineData("Version 10.0.2600, address 192.168.100.200.")]
    [InlineData("Call 555-1234 or 0123456.")]
    [InlineData("Open IMG2024 or 1080p.")]
    [InlineData("1234567890123")]
    [InlineData("Go to github.com and example.org.")]
    [InlineData("C++ and 2+2 and a+b.")]
    [InlineData("")]
    public void Forms_that_are_read_well_or_are_no_plain_number_stay(string text)
    {
        Assert.Equal(text, SpokenForms.For(text, "en"));
        Assert.Equal(text, SpokenForms.For(text, "ru"));
    }

    [Theory]
    [InlineData("It is 45% done.", "en", "It is 45 percent done.")]
    [InlineData("Up 250 %.", "en", "Up two hundred fifty percent.")]
    [InlineData("Готово на 45%.", "ru", "Готово на 45 процентов.")]
    [InlineData("1%, 2%, 11%, 21%, 24%", "ru", "1 процент, 2 процента, 11 процентов, 21 процент, 24 процента")]
    [InlineData("2,5%", "ru", "2,5 процента")]
    [InlineData("$1 or $5 or $1,250.", "en", "1 dollar or 5 dollars or one thousand two hundred fifty dollars.")]
    [InlineData("€20, £30, RM1,250, RM 40", "en", "20 euros, 30 pounds, one thousand two hundred fifty ringgit, 40 ringgit")]
    [InlineData("Всего $1250 и €20.", "ru", "Всего тысяча двести пятьдесят долларов и 20 евро.")]
    public void Percent_and_money_are_said_after_the_number(string text, string language, string expected) =>
        Assert.Equal(expected, SpokenForms.For(text, language));

    [Theory]
    [InlineData("I saved report.xlsx in Documents.", "en", "I saved report dot X L S X in Documents.")]
    [InlineData("Open notes.TXT.", "en", "Open notes dot T X T.")]
    [InlineData("Play song.mp3 now", "en", "Play song dot M P 3 now")]
    [InlineData("Файл report.xlsx готов.", "ru", "Файл report точка икс эль эс икс готов.")]
    [InlineData("Это план.pdf.", "ru", "Это план точка пэ дэ эф.")]
    public void The_ending_of_a_file_is_spelled(string text, string language, string expected) =>
        Assert.Equal(expected, SpokenForms.For(text, language));

    [Theory]
    [InlineData("Press Ctrl+S to save.", "en", "Press Control S to save.")]
    [InlineData("Press ctrl + shift + Esc or Alt+F4.", "en", "Press Control Shift Esc or Alt F4.")]
    [InlineData("Нажмите Ctrl+S.", "ru", "Нажмите контрол эс.")]
    [InlineData("Нажмите Win+Shift+S или Alt+F4.", "ru", "Нажмите вин шифт эс или альт эф 4.")]
    [InlineData("Нажмите Ctrl+Enter.", "ru", "Нажмите контрол Enter.")]
    public void Keys_pressed_together_are_said_one_after_the_other(string text, string language, string expected) =>
        Assert.Equal(expected, SpokenForms.For(text, language));

    [Fact]
    public void No_text_makes_it_fail()
    {
        const string signs = "09125,. %$€RM+:/-xls.txtCtrl+Ы\u0301\uD835\uDC00\0";
        var random = new Random(1);
        for (int round = 0; round < 5000; round++)
        {
            string text = new(Enumerable.Range(0, random.Next(0, 120)).Select(_ => signs[random.Next(signs.Length)]).ToArray());
            Assert.NotNull(SpokenForms.For(text, "en"));
            Assert.NotNull(SpokenForms.For(text, "ru"));
        }
    }
}
