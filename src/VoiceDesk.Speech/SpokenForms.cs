using System.Globalization;
using System.Text.RegularExpressions;

namespace VoiceDesk.Speech;

/// <summary>
/// Writes out what the natural voice reads wrong: long numbers, percent, money, file endings and keys.
/// </summary>
/// <remarks>
/// Found by sending sentences through the voice and back through the speech model. "1250" was heard as 1050 and 150 in both
/// languages, "45%" was lost in Russian, and "report.xlsx" and "Ctrl+S" were not words at all. Numbers below 100,
/// times and dates came back right and are not touched.
/// A Russian number is always in its basic form, so "в 2024 году" is said with the wrong ending, but with the right number.
/// </remarks>
internal static partial class SpokenForms
{
    // A number that is a part of something else, such as a date, a version, an address or a name, is left alone.
    private const string Before = @"(?<![\w.,:/\\\-+#])(?<money>[$€£]|RM ?)?";
    private const string After = @"(?<percent> ?%)?(?![\w:/\\\-]|[.,]\d)";

    [GeneratedRegex(Before + @"(?<whole>\d{1,3}(?:,\d{3})+|\d+)(?:\.(?<part>\d+))?" + After)]
    private static partial Regex EnglishNumber();

    [GeneratedRegex(Before + @"(?<whole>\d{1,3}(?: \d{3})+|\d+)(?:[.,](?<part>\d+))?" + After)]
    private static partial Regex RussianNumber();

    [GeneratedRegex(@"(?<=[\w)])\.(pdf|txt|csv|xlsx?|docx|pptx?|png|jpe?g|gif|svg|mp3|mp4|html?|css|json|js|xml|exe|dll|md)(?!\w|\.\w)", RegexOptions.IgnoreCase)]
    private static partial Regex FileEnding();

    [GeneratedRegex(@"\b(?:Ctrl|Control|Alt|Shift|Win)(?: ?\+ ?\w+)+", RegexOptions.IgnoreCase)]
    private static partial Regex Keys();

    private static readonly Dictionary<char, string> RussianLetters = new()
    {
        ['A'] = "а", ['B'] = "бэ", ['C'] = "цэ", ['D'] = "дэ", ['E'] = "е", ['F'] = "эф", ['G'] = "джи", ['H'] = "аш", ['I'] = "и",
        ['J'] = "джей", ['K'] = "ка", ['L'] = "эль", ['M'] = "эм", ['N'] = "эн", ['O'] = "о", ['P'] = "пэ", ['Q'] = "ку", ['R'] = "эр",
        ['S'] = "эс", ['T'] = "тэ", ['U'] = "у", ['V'] = "вэ", ['W'] = "дабл ю", ['X'] = "икс", ['Y'] = "игрек", ['Z'] = "зет",
    };

    /// <summary>The text as the voice should get it.</summary>
    /// <param name="language">"en" or "ru".</param>
    public static string For(string text, string language)
    {
        bool russian = language == "ru";
        text = FileEnding().Replace(text, ending => (russian ? " точка " : " dot ") + Spell(ending.Groups[1].Value, russian));
        text = Keys().Replace(text, keys => string.Join(' ', keys.Value.Split('+').Select(key => Key(key.Trim(), russian))));
        return (russian ? RussianNumber() : EnglishNumber()).Replace(text, number => Number(number, russian));
    }

    private static string Spell(string letters, bool russian) =>
        string.Join(' ', letters.ToUpperInvariant().Select(c => russian && RussianLetters.TryGetValue(c, out string? name) ? name : c.ToString()));

    private static string Key(string key, bool russian) => key.ToLowerInvariant() switch
    {
        "ctrl" or "control" => russian ? "контрол" : "Control",
        "alt" => russian ? "альт" : "Alt",
        "shift" => russian ? "шифт" : "Shift",
        "win" => russian ? "вин" : "Win",
        // A single letter, and F1 to F12.
        { Length: 1 } => Spell(key, russian),
        ['f', >= '1' and <= '9', ..] function when russian && function.Length <= 3 => "эф " + function[1..],
        _ => key,
    };

    private static string Number(Match number, bool russian)
    {
        string digits = number.Groups["whole"].Value.Replace(",", "").Replace(" ", "");
        string money = number.Groups["money"].Value.Trim(), part = number.Groups["part"].Value;
        bool percent = number.Groups["percent"].Success;
        // A zero in front makes it a code, and a longer one is no amount that anybody says.
        if (digits.Length > 12 || digits.Length > 1 && digits[0] == '0') return number.Value;
        long whole = long.Parse(digits, CultureInfo.InvariantCulture);
        if (whole < 100 && money == "" && !percent) return number.Value;

        string said = digits;
        if (whole >= 100) said = russian ? Russian(whole) : English(whole);
        if (part != "")
            said += whole < 100 ? (russian ? "," : ".") + part : (russian ? " запятая " : " point ") + string.Join(' ', part.AsEnumerable());

        if (percent) said += russian ? " " + (part != "" ? "процента" : Form(whole, "процент", "процента", "процентов")) : " percent";
        if (money != "") said += " " + Money(money, whole, part != "", russian);
        return said;
    }

    private static string Money(string sign, long whole, bool parts, bool russian) => (sign, russian) switch
    {
        ("$", true) => parts ? "доллара" : Form(whole, "доллар", "доллара", "долларов"),
        ("€", true) => "евро",
        ("£", true) => parts ? "фунта" : Form(whole, "фунт", "фунта", "фунтов"),
        (_, true) => parts ? "ринггита" : Form(whole, "ринггит", "ринггита", "ринггитов"),
        ("$", _) => whole == 1 && !parts ? "dollar" : "dollars",
        ("€", _) => whole == 1 && !parts ? "euro" : "euros",
        ("£", _) => whole == 1 && !parts ? "pound" : "pounds",
        _ => "ringgit",
    };

    // ---- Numbers ----

    private static readonly string[] EnglishOnes =
        ("zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen").Split(' ');
    private static readonly string[] EnglishTens = "- - twenty thirty forty fifty sixty seventy eighty ninety".Split(' ');
    private static readonly string[] EnglishScales = ["", " thousand", " million", " billion"];

    private static readonly string[] RussianOnes =
        ("- один два три четыре пять шесть семь восемь девять десять одиннадцать двенадцать тринадцать четырнадцать пятнадцать "
         + "шестнадцать семнадцать восемнадцать девятнадцать").Split(' ');
    private static readonly string[] RussianTens =
        "- - двадцать тридцать сорок пятьдесят шестьдесят семьдесят восемьдесят девяносто".Split(' ');
    private static readonly string[] RussianHundreds =
        "- сто двести триста четыреста пятьсот шестьсот семьсот восемьсот девятьсот".Split(' ');

    /// <summary>The groups of three digits that are not 0, from the left, each with its place: 0 for ones, 1 for thousands.</summary>
    private static IEnumerable<(int Value, int Place)> Groups(long number)
    {
        for (int place = 3; place >= 0; place--)
        {
            int value = (int)(number / (long)Math.Pow(1000, place) % 1000);
            if (value > 0) yield return (value, place);
        }
    }

    private static string English(long number) => string.Join(' ', Groups(number).Select(group =>
    {
        var words = new List<string>();
        int rest = group.Value % 100;
        if (group.Value >= 100) words.Add(EnglishOnes[group.Value / 100] + " hundred");
        if (rest is > 0 and < 20) words.Add(EnglishOnes[rest]);
        else if (rest >= 20) words.Add(EnglishTens[rest / 10] + (rest % 10 > 0 ? "-" + EnglishOnes[rest % 10] : ""));
        return string.Join(' ', words) + EnglishScales[group.Place];
    }));

    private static string Russian(long number) => string.Join(' ', Groups(number).Select(group =>
    {
        // Just "тысяча" and not "одна тысяча", as people say it.
        if (group is (1, 1) && number < 2000) return "тысяча";

        var words = new List<string>();
        int rest = group.Value % 100;
        if (group.Value >= 100) words.Add(RussianHundreds[group.Value / 100]);
        if (rest >= 20) words.Add(RussianTens[rest / 10]);
        int one = rest < 20 ? rest : rest % 10;
        // A thousand is a she in Russian.
        if (one > 0) words.Add(group.Place == 1 && one == 1 ? "одна" : group.Place == 1 && one == 2 ? "две" : RussianOnes[one]);
        if (group.Place == 1) words.Add(Form(group.Value, "тысяча", "тысячи", "тысяч"));
        if (group.Place == 2) words.Add(Form(group.Value, "миллион", "миллиона", "миллионов"));
        if (group.Place == 3) words.Add(Form(group.Value, "миллиард", "миллиарда", "миллиардов"));
        return string.Join(' ', words);
    }));

    /// <summary>The form of a Russian word after a number: 1 файл, 2 файла, 5 файлов.</summary>
    private static string Form(long number, string one, string few, string many) =>
        number % 100 is >= 11 and <= 14 ? many : (number % 10) switch { 1 => one, >= 2 and <= 4 => few, _ => many };
}
