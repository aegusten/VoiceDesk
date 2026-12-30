using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VoiceDesk.Core;

/// <summary>
/// Says which clicks, keys and commands need the person's yes, from what Windows says is on the
/// screen. Only rules over words live here, so every one of them has a plain test.
/// </summary>
public static class Risk
{
    /// <summary>The longest name that is looked at and shown.</summary>
    public const int LongestName = 200;

    /// <summary>A link or a row counts only up to this many words: longer ones are headlines and subjects.</summary>
    private const int ShortName = 4;

    private const int Delete = 0x2E, Space = 0x20;

    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Risky = new(
        @"\b(?:delete|uninstall|discard|erase|wipe|unsend|pay|buy|purchase|donate|publish|submit|overwrite"
        + @"|remove\b(?! (?:all )?(?:filter|format|highlight|split|hyperlink))"
        + @"|send\b(?! (?:to back|backward|behind))"
        + @"|place (?:\w+ )?(?:order|bid|bet)"
        + @"|(?:complete|confirm|finish) (?:\w+ )?(?:order|purchase|payment|booking|transfer)"
        + @"|(?:order|book) now"
        + @"|empty (?:\w+ )*(?:bin|trash|folder|junk|spam)"
        + @"|move to (?:the )?(?:recycle bin|bin|trash)"
        + @"|cancel (?:\w+ )?(?:order|subscription|booking|reservation|membership)"
        + @"|transfer (?:money|funds)|reset this pc"
        + @"|approve|merge pull request|(?:squash|rebase) and merge|confirm merge|push origin|commit (?:and|&) push|sync changes"
        + @"|clear (?:\w+ )?data|end task"
        + @"|don't save|without saving"
        + @"|отправить|отправь|отослать|удалить|удали|стереть|оплатить|заплатить|купить|опубликовать|разместить|выложить"
        + @"|деинсталлировать|перезаписать|не сохранять|без сохранения"
        + @"|оформить (?:заказ|покупку|подписку)|подтвердить (?:заказ|оплату|платеж|покупку|перевод)"
        + @"|очистить корзину|переместить в корзину|перевести (?:деньги|средства)"
        + @"|отменить (?:заказ|подписку|бронирование|изменения)"
        + @"|одобрить|утвердить|очистить данные|снять задачу|завершить (?:задачу|процесс)|синхронизировать изменения)\b"
        // Post is a verb only at the start or after "and": "New post" and "View post" open something.
        + @"|(?:^|\band |& |^yes,? )post\b"
        // These are the whole name: "Show comment" and "Call history" open something.
        + @"|^(?:confirm|push|comment|(?:(?:video|voice|audio) )?call"
        + @"|подтвердить|комментировать|прокомментировать|позвонить|вызов|(?:видео|аудио)?звонок)$", Plain);

    /// <summary>"Don't send" and "Undo delete" name the thing and do the opposite.</summary>
    private static readonly Regex Opposite = new(@"^(?:don't|do not|undo) (?!save\b)\S+(?: \S+){0,2}$", Plain);

    /// <summary>In most programs Format is about letters and cells. Only in the file manager is it about a disk.</summary>
    private static readonly Regex FormatDisk = new(@"^(?:format|форматировать)\W*$", Plain);

    /// <summary>The button that lets a dialog go ahead. What it does is written in the dialog, not on it.</summary>
    private static readonly Regex GoAhead = new(
        @"^(?:yes|ok|okay|continue|proceed|accept|agree|start|apply|replace|да|ок|продолжить|принять|начать|применить|заменить)\b", Plain);

    private static readonly Regex RiskyDialog = new(
        @"\b(?:deleting|deletion|deleted|removed|formatting will|permanently|replace|cannot be undone|can't be undone"
        + @"|удаление|безвозвратно|заменить|форматирование|нельзя отменить)\b|\b(?:format|форматирование) .*\(\w:\)", Plain);

    /// <summary>Here the letter N alone throws the work away.</summary>
    private static readonly Regex Unsaved = new(@"\b(?:save (?:your |the |these )?changes|want to save|сохранить изменения)\b", Plain);

    private static readonly Regex Chat = new(
        @"^(?:(?:type|write|enter|send|add|compose|введите|напишите|написать)\s+)?(?:(?:a|an|your|new|ваше|новое)\s+)*"
        + @"(?:message|reply|comment|сообщение|ответ|комментарий)\b(?! (?:body|text))", Plain);

    /// <summary>Here Return sends, and many of these programs do not name the box they are typed into.</summary>
    private static readonly HashSet<string> ChatPrograms = new()
    {
        "telegram", "whatsapp", "whatsapp.root", "slack", "discord", "ms-teams", "teams", "signal",
    };

    private static readonly Regex Search = new(@"\b(?:search|find|jump to|поиск|найти|искать)\b", Plain);

    private static readonly Regex Bin = new(@"^(?:recycle bin|trash|bin|deleted items|deleted|корзина|удаленные)\b", Plain);

    // Where a command may begin: at the start of a line, after a prompt or a separator, or behind a
    // program that runs another one. A folder in front of the name does not hide it.
    private const string Begin =
        @"(?:^|[;|&({`""'>$#%]|\b(?:sudo|xargs|wsl|git|start|call|cmd(?:\.exe)? /[ck])\s|\s-(?:c|command|exec)\s)\s*(?:\S*[\\/])?";

    /// <summary>A question for help does nothing.</summary>
    private const string NoHelp = @"(?!\s*(?:--help\b|/\?))";

    private static readonly Regex Harms = new(
        Begin + @"(?:rm|del|erase|rd|rmdir|ri|dd|shred|scp|sftp|rsync|diskpart|shutdown|reboot|poweroff|mkfs\S*)(?:\.exe)?(?=\s|$)" + NoHelp
        // Further on in a line as well, since many programs run another one: ssh, timeout, docker exec.
        // Not behind a command that only reads or writes the word.
        + @"|(?<!\b(?:cd|grep|rg|findstr|echo|man|help|get-help|which|where|git (?:commit|log|grep|show))\b[^;|&\n]*)"
        + @"(?<=\S[ \t]+)(?:(?:rm|rmdir|del|erase|shred)(?=[ \t]+\S)|(?:reboot|poweroff|shutdown)(?=\s|$))" + NoHelp
        + @"|\baws\b[^;|&\n]*\s(?:rm|rb|mv|sync|delete-\S+|terminate-\S+)\s|\bwsl\b.*\s--unregister\b"
        + @"|\bformat(?:\.com)?\s+[a-z]:"
        + @"|\b(?:remove|clear|stop|restart|uninstall|format)-(?:item|content|computer|recyclebin|disk|volume|partition|package|service|module|appxpackage)"
        + @"|\b(?:reg|sc|kubectl|vssadmin)(?:\.exe)?\s+delete\b|\b(?:schtasks|net user)\b.*/delete|\bcipher\b.*/w|\brobocopy\b.*/mir|\bfind\b.*-delete"
        + @"|\bgit\b[^;|&\n]*\s(?:(?:push|clean|restore)\b|reset\b.*--hard|checkout\s+(?:--|\.)|branch\s+-d\b)"
        + @"|\b(?:npm|yarn|pnpm|cargo)\s+(?:un)?publish\b|\bnuget\s+push\b|\btwine\s+upload\b"
        + @"|\bdocker\b.*\b(?:rm|rmi|prune|push)\b|\bdocker\b.*\bdown\b.*\s-v|\bterraform\s+(?:apply|destroy)\b"
        + @"|\b(?:winget|choco|scoop|pip3?|apt|apt-get)\s+(?:uninstall|remove|purge)\b"
        + @"|\bgh\s+\w+\s+(?:create|delete|merge|comment|close|edit)\b"
        + @"|\bdrop\s+(?:table|database|schema)\b|\btruncate\s+table\b|\bdelete\s+from\b"
        // For curl a small letter is another option: -f and -t send nothing.
        + @"|\bcurl\b.*\s(?:(?-i:-d|-F|-T|-X\s*(?!GET)\S)|--request|--data|--form|--upload-file)"
        + @"|\b(?:invoke-(?:webrequest|restmethod)|iwr|irm)\b.*-method\s+(?!get)|\bsend-mailmessage\b"
        // These run something that cannot be read here.
        + @"|\b(?:iex|invoke-expression)\b|\|\s*(?:ba|z)?sh\b|\b(?:powershell|pwsh)\b.*\s-(?:e|ec|en|enc\w*)\s",
        Plain | RegexOptions.Multiline, TimeSpan.FromMilliseconds(250));

    /// <summary>True when a click here needs a yes.</summary>
    public static bool Click(ScreenPart part)
    {
        if (!part.Read) return true;
        string name = Clean(part.Name);
        return part.Kind switch
        {
            // A button always does something, and what this one does can be seen only by the person.
            PartKind.Button => name.Length == 0 || Named(name) || Agrees(name, part)
                || (part.Program is "explorer" or "mmc" && FormatDisk.IsMatch(name)),
            // A drawing, a game or a remote desktop has no names at all. Asking there would mean asking on every click.
            PartKind.Other => Starts(name),
            _ => false,
        };
    }

    /// <summary>True when letting go of something here may delete it.</summary>
    public static bool Drop(ScreenPart part) => Click(part) || Bin.IsMatch(Clean(part.Name));

    /// <summary>True for a key press that is worth a look at what has the keyboard.</summary>
    public static bool MayMatter(int[] keys)
    {
        if (keys.Contains(Keys.Win)) return false;
        bool alt = keys.Contains(Keys.Alt);
        if (keys.Contains(Delete)) return true;
        if (keys.Contains(Keys.Enter)) return !alt;
        if (keys.Contains(Keys.Ctrl)) return !alt && keys.Contains('D');
        return keys.Any(key => key is Space or >= 'A' and <= 'Z');
    }

    /// <summary>
    /// True when this press needs a yes, with the keyboard where it is. The lines of a terminal are not
    /// judged here but by <see cref="Command"/>.
    /// </summary>
    public static bool Press(int[] keys, ScreenPart part)
    {
        if (!MayMatter(keys)) return false;
        bool ctrl = keys.Contains(Keys.Ctrl), alt = keys.Contains(Keys.Alt);
        if (ctrl && keys.Contains(Keys.Enter)) return true;
        if (part.Terminal) return false;

        bool text = part.Read && part.Kind == PartKind.TextBox;
        // In a text it takes a letter away, and undo brings that back.
        // Excel brings an emptied cell back as well.
        if (keys.Contains(Delete)) return !text && !(part.Read && part.Program == "excel" && part.Kind != PartKind.Button);
        if (keys.Contains(Keys.Enter)) return Return(part, keys.Contains(Keys.Shift));
        if (alt && keys.Contains('S') && part.Program is "outlook" or "olk") return true;
        if (text) return false;
        if (ctrl) return part.Program is "explorer" or "outlook" or "olk";
        // In a dialog the letter of a button presses it, with Alt and without.
        if (!keys.Contains(Space)) return part.Dialog is { } dialog && (Warns(dialog) || Unsaved.IsMatch(dialog));
        return (!part.Read || part.Kind == PartKind.Button) && Click(part);
    }

    private static bool Return(ScreenPart part, bool shift)
    {
        if (!part.Read) return true;
        if (part.Kind == PartKind.Button) return Click(part);
        if (part.Kind is PartKind.TextBox or PartKind.Document)
        {
            if (shift) return false;
            string box = Clean(part.Name);
            if (Chat.IsMatch(box) || (ChatPrograms.Contains(part.Program) && !Search.IsMatch(box))) return true;
        }
        else if (!shift && ChatPrograms.Contains(part.Program) && Clean(part.Name).Length == 0)
        {
            // Some of them draw their own box, and Windows knows it only as something without a name.
            return true;
        }
        else if (Click(part))
        {
            return true;
        }
        if (part.DefaultButton is { } button) return Named(Clean(button)) || Agrees(Clean(button), part);
        return part.Dialog is { } dialog && Warns(dialog);
    }

    /// <summary>True when one of these command lines destroys or sends something, or hides what it does.</summary>
    public static bool Command(string lines) => Harm(lines) != null;

    /// <summary>
    /// The line that destroys or sends something, as it is shown to the person. Of a long line it is
    /// the part that does it. Null when there is none.
    /// </summary>
    public static string? Harm(string lines)
    {
        try
        {
            string? first = null;
            int more = 0;
            foreach (string line in lines.Split('\n'))
            {
                if (Harms.Match(line) is not { Success: true } harm) continue;
                if (first == null) first = Around(line, harm.Index, harm.Length);
                else more++;
            }
            return first == null || more == 0 ? first : $"{first} (and {more} more)";
        }
        catch (RegexMatchTimeoutException)
        {
            return Ends(lines); // too much text to look through, so nobody can say what it does
        }
    }

    /// <summary>The start and the end of a long text, with how long it is: what is left out is told and not hidden.</summary>
    public static string Ends(string text)
    {
        string plain = Squeezed(text);
        return plain.Length <= MostShown ? plain : $"{plain[..(MostShown * 2 / 3)]} ... {plain[^(MostShown / 3)..]} ({plain.Length} letters)";
    }

    /// <summary>The most of a text or a command that is shown.</summary>
    private const int MostShown = 150;

    private static string Around(string line, int at, int length)
    {
        if (length > MostShown) return Ends(line.Substring(at, length));
        if (line.Length <= MostShown) return Squeezed(line);
        int from = Math.Clamp(at - (MostShown - length) / 2, 0, line.Length - MostShown);
        return (from > 0 ? "... " : "") + Squeezed(line.Substring(from, MostShown)) + (from + MostShown < line.Length ? " ..." : "");
    }

    /// <summary>
    /// A name as it is compared and shown: one line, without the sign that marks an access key and
    /// without signs that cannot be seen, which could hide a word or turn the text around.
    /// </summary>
    public static string Clean(string? name) => Squeezed(name, LongestName, access: true);

    private static string Squeezed(string? name, int longest = int.MaxValue, bool access = false)
    {
        var plain = new StringBuilder();
        string text = name ?? "";
        for (int i = 0; i < text.Length && plain.Length < longest; i++)
        {
            char sign = text[i];
            if (access && sign == '&' && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1])) continue;
            if (char.IsWhiteSpace(sign) || char.IsControl(sign))
            {
                if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(sign) != UnicodeCategory.Format)
            {
                plain.Append(sign switch { '\u2019' => '\'', 'ё' => 'е', 'Ё' => 'Е', _ => sign });
            }
        }
        return plain.ToString().Trim();
    }

    private static bool Named(string name) => Risky.IsMatch(name) && !Opposite.IsMatch(name);

    private static bool Starts(string name) =>
        Risky.Match(name) is { Success: true, Index: 0 } && name.Count(sign => sign == ' ') < ShortName;

    /// <summary>True for a button like Yes or OK, which does what the dialog around it says.</summary>
    public static bool LetsGoAhead(string name) => GoAhead.IsMatch(Clean(name));

    private static bool Agrees(string button, ScreenPart part) =>
        part.Dialog is { } dialog && GoAhead.IsMatch(button) && Warns(dialog);

    private static bool Warns(string dialog)
    {
        string words = string.Join(' ', dialog.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace('ё', 'е').Replace('\u2019', '\'');
        return Risky.IsMatch(words) || RiskyDialog.IsMatch(words);
    }
}
