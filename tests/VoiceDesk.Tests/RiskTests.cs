namespace VoiceDesk.Tests;

/// <summary>Which names, keys and commands need the person's click first, and which must not be asked about.</summary>
public class RiskTests
{
    private static ScreenPart Button(string name, string? dialog = null, string program = "app") =>
        new() { Kind = PartKind.Button, Name = name, Dialog = dialog, Program = program };

    private static ScreenPart Part(PartKind kind, string name = "") => new() { Kind = kind, Name = name };

    // ---- Names ----

    [Theory]
    [InlineData("Send")]
    [InlineData("Send (Ctrl-Enter)")]
    [InlineData("SEND")]
    [InlineData("Save and send")]
    [InlineData("Delete")]
    [InlineData("&Delete")]
    [InlineData("De\u00ADlete")]
    [InlineData("I understand the consequences, delete this repository")]
    [InlineData("Remove")]
    [InlineData("Pay $30.00")]
    [InlineData("Buy now")]
    [InlineData("Place your order")]
    [InlineData("Confirm and pay")]
    [InlineData("Confirm")]
    [InlineData("Submit")]
    [InlineData("Post")]
    [InlineData("Yes, post")]
    [InlineData("Publish")]
    [InlineData("Uninstall")]
    [InlineData("Discard changes")]
    [InlineData("Don't Save")]
    [InlineData("Don\u2019t save")]
    [InlineData("Empty Recycle Bin")]
    [InlineData("Move to Trash")]
    [InlineData("Cancel subscription")]
    [InlineData("Comment")]
    [InlineData("Call")]
    [InlineData("Video call")]
    [InlineData("Squash and merge")]
    [InlineData("Confirm squash and merge")]
    [InlineData("Rebase and merge")]
    [InlineData("Merge pull request")]
    [InlineData("Confirm merge")]
    [InlineData("Push origin")]
    [InlineData("Commit & Push")]
    [InlineData("Sync Changes 2")]
    [InlineData("Approve")]
    [InlineData("Approve changes")]
    [InlineData("Clear data")]
    [InlineData("Clear browsing data")]
    [InlineData("End task")]
    [InlineData("Комментировать")]
    [InlineData("Позвонить")]
    [InlineData("Видеозвонок")]
    [InlineData("Одобрить")]
    [InlineData("Утвердить")]
    [InlineData("Очистить данные")]
    [InlineData("Снять задачу")]
    [InlineData("Завершить процесс")]
    [InlineData("Синхронизировать изменения")]
    [InlineData("Отправить")]
    [InlineData("Удалить")]
    [InlineData("Оплатить")]
    [InlineData("Купить")]
    [InlineData("Оформить заказ")]
    [InlineData("Подтвердить платёж")]
    [InlineData("Опубликовать")]
    [InlineData("Очистить корзину")]
    [InlineData("Переместить в корзину")]
    [InlineData("Не сохранять")]
    public void A_button_with_such_a_name_is_asked_about(string name) => Assert.True(Risk.Click(Button(name)));

    [Theory]
    [InlineData("OK")]
    [InlineData("Cancel")]
    [InlineData("Save")]
    [InlineData("Open")]
    [InlineData("Undo send")]
    [InlineData("Don't send")]
    [InlineData("Sent items")]
    [InlineData("Send to back")]
    [InlineData("Posts")]
    [InlineData("New post")]
    [InlineData("Show comment")]
    [InlineData("New comment")]
    [InlineData("Call history")]
    [InlineData("Approved")]
    [InlineData("Merge cells")]
    [InlineData("Task view")]
    [InlineData("Format Painter")]
    [InlineData("Format")]
    [InlineData("Remove filter")]
    [InlineData("Payments")]
    [InlineData("Seven")]
    [InlineData("Отправленные")]
    [InlineData("В корзину")]
    [InlineData("Отмена")]
    [InlineData("Перевести")]
    public void A_button_with_a_harmless_name_is_not(string name) => Assert.False(Risk.Click(Button(name)));

    [Theory]
    [InlineData("Format...", "explorer", true)]
    [InlineData("Форматировать…", "explorer", true)]
    [InlineData("Format...", "excel", false)]
    public void Format_counts_only_where_it_means_a_disk(string name, string program, bool asked) =>
        Assert.Equal(asked, Risk.Click(Button(name, program: program)));

    [Theory]
    [InlineData("Delete", true)]
    [InlineData("Send message", true)]
    [InlineData("How to delete a file in Windows 11", false)]
    [InlineData("Learn when to delete", false)]
    [InlineData("Delete files you no longer need today", false)]
    [InlineData("Bob: please send the report", false)]
    public void Other_things_on_a_page_count_only_when_the_name_is_short_and_starts_with_it(string name, bool asked) =>
        Assert.Equal(asked, Risk.Click(Part(PartKind.Other, name)));

    [Theory]
    [InlineData(PartKind.Inert)]
    [InlineData(PartKind.TextBox)]
    [InlineData(PartKind.Document)]
    public void A_click_into_text_or_on_a_tick_box_is_never_asked_about(PartKind kind) =>
        Assert.False(Risk.Click(Part(kind, "Delete")));

    [Theory]
    [InlineData("Yes", "Delete File Are you sure you want to delete this file?", true)]
    [InlineData("OK", "Format USB Drive (E:) Formatting will erase all data", true)]
    [InlineData("Start", "Format USB Drive (E:)", true)]
    [InlineData("Да", "Удаление Удалить файл безвозвратно?", true)]
    [InlineData("Yes", "Confirm Save As a.txt already exists. Do you want to replace it?", true)]
    [InlineData("No", "Delete File Are you sure?", false)]
    [InlineData("Cancel", "Delete File Are you sure?", false)]
    [InlineData("OK", "Settings saved", false)]
    [InlineData("OK", null, false)]
    public void A_yes_counts_by_what_its_dialog_says(string button, string? dialog, bool asked) =>
        Assert.Equal(asked, Risk.Click(Button(button, dialog)));

    // ---- No name ----

    [Fact]
    public void What_could_not_be_read_is_asked_about() => Assert.True(Risk.Click(ScreenPart.Unread("Some window")));

    [Fact]
    public void A_button_without_a_name_is_asked_about() => Assert.True(Risk.Click(Button("")));

    [Fact]
    public void A_drawing_without_a_name_is_not() => Assert.False(Risk.Click(Part(PartKind.Other)));

    // ---- Keys ----

    private static bool Press(string keys, ScreenPart part) => Risk.Press(Keys.Parse(keys, out _)![0], part);

    [Theory]
    [InlineData("Delete")]
    [InlineData("shift+Delete")]
    public void Delete_is_asked_about_unless_it_only_takes_letters_away(string keys)
    {
        Assert.True(Press(keys, Part(PartKind.Other, "report.docx")));
        Assert.True(Press(keys, Part(PartKind.Document, "Inbox")));
        Assert.True(Press(keys, ScreenPart.Unread("")));
        Assert.False(Press(keys, Part(PartKind.TextBox, "Name")));
    }

    [Theory]
    [InlineData(PartKind.TextBox)]
    [InlineData(PartKind.Document)]
    [InlineData(PartKind.Other)]
    public void Ctrl_enter_is_always_asked_about(PartKind kind) => Assert.True(Press("ctrl+Return", Part(kind)));

    [Fact]
    public void Return_counts_by_the_control_that_has_the_keyboard()
    {
        Assert.True(Press("Return", Button("Send")));
        Assert.True(Press("Return", Button("Yes", "Delete File")));
        Assert.True(Press("Return", ScreenPart.Unread("")));
        Assert.False(Press("Return", Button("Cancel", "Delete File")));
        Assert.False(Press("Return", Part(PartKind.TextBox, "Search")));
        Assert.False(Press("Return", Part(PartKind.Other, "report.docx")));
        Assert.False(Press("Return", Part(PartKind.Document, "Delete me.txt")));
    }

    [Fact]
    public void Return_counts_by_the_default_button_when_the_keyboard_is_elsewhere()
    {
        ScreenPart box = Part(PartKind.TextBox, "Amount");
        Assert.True(Press("Return", box with { DefaultButton = "Pay" }));
        Assert.True(Press("Return", box with { DefaultButton = "OK", Dialog = "Delete File Sure?" }));
        Assert.True(Press("Return", box with { Dialog = "Delete File Sure?" }));
        Assert.False(Press("Return", box with { DefaultButton = "No", Dialog = "Delete File Sure?" }));
        Assert.False(Press("Return", box with { DefaultButton = "OK", Dialog = "Rename" }));
    }

    [Theory]
    [InlineData("Type a message", true)]
    [InlineData("Message #general", true)]
    [InlineData("Write a comment", true)]
    [InlineData("Введите сообщение", true)]
    [InlineData("Message Body", false)]
    [InlineData("Search messages", false)]
    public void Return_in_a_chat_box_sends(string box, bool asked)
    {
        Assert.Equal(asked, Press("Return", Part(PartKind.TextBox, box)));
        Assert.False(Press("shift+Return", Part(PartKind.TextBox, box)));
    }

    [Theory]
    [InlineData("telegram")]
    [InlineData("whatsapp")]
    [InlineData("whatsapp.root")]
    [InlineData("slack")]
    [InlineData("discord")]
    [InlineData("ms-teams")]
    [InlineData("teams")]
    [InlineData("signal")]
    public void Return_in_a_chat_program_sends_whatever_the_box_is_called(string program)
    {
        foreach (PartKind kind in new[] { PartKind.TextBox, PartKind.Document, PartKind.Other })
            Assert.True(Press("Return", Part(kind) with { Program = program }), kind.ToString());
        Assert.True(Press("Return", Part(PartKind.TextBox, "Bob") with { Program = program }));
        Assert.False(Press("shift+Return", Part(PartKind.TextBox) with { Program = program }));
        Assert.False(Press("Return", Part(PartKind.TextBox, "Search") with { Program = program }));
        Assert.False(Press("Return", Part(PartKind.TextBox, "Поиск") with { Program = program }));
        Assert.False(Press("Return", Part(PartKind.Other, "Bob, 2 new") with { Program = program }));
        Assert.False(Press("Return", Part(PartKind.TextBox) with { Program = "notepad" }));
    }

    [Fact]
    public void Delete_in_a_sheet_can_be_undone()
    {
        Assert.False(Press("Delete", Part(PartKind.Other, "A1") with { Program = "excel" }));
        Assert.True(Press("Delete", Part(PartKind.Other, "A1") with { Program = "explorer" }));
    }

    [Fact]
    public void Space_presses_the_button_that_has_the_keyboard()
    {
        Assert.True(Press("space", Button("Delete")));
        Assert.False(Press("space", Button("Play")));
        Assert.False(Press("space", Part(PartKind.TextBox, "Delete")));
    }

    [Fact]
    public void A_letter_can_say_yes_to_a_dialog()
    {
        ScreenPart no = Button("No", "Delete File Are you sure?");
        Assert.True(Press("y", no));
        Assert.True(Press("alt+y", no));
        Assert.False(Press("y", Button("No", "Rename")));
        Assert.False(Press("y", Part(PartKind.TextBox) with { Dialog = "Delete File" }));
        Assert.False(Press("y", Part(PartKind.Other)));
    }

    [Theory]
    [InlineData("Notepad Do you want to save changes to a.txt?", true)]
    [InlineData("Сохранить изменения в файле a.txt?", true)]
    [InlineData("Save As File name:", false)]
    public void A_letter_can_throw_away_what_was_not_saved(string dialog, bool asked)
    {
        Assert.Equal(asked, Press("n", Button("Save", dialog)));
        Assert.Equal(asked, Press("alt+n", Button("Save", dialog)));
        // Return presses Save, and that loses nothing.
        Assert.False(Press("Return", Button("Save", dialog)));
    }

    [Fact]
    public void Some_programs_have_keys_of_their_own_for_it()
    {
        Assert.True(Press("ctrl+d", Part(PartKind.Other, "a.txt") with { Program = "explorer" }));
        Assert.False(Press("ctrl+d", Part(PartKind.Other, "page") with { Program = "chrome" }));
        Assert.True(Press("alt+s", Part(PartKind.TextBox) with { Program = "outlook" }));
        Assert.True(Press("alt+s", Part(PartKind.TextBox) with { Program = "olk" }));
        Assert.False(Press("alt+s", Part(PartKind.TextBox) with { Program = "winword" }));
    }

    [Theory]
    [InlineData("Return", true)]
    [InlineData("Delete", true)]
    [InlineData("space", true)]
    [InlineData("alt+y", true)]
    [InlineData("ctrl+d", true)]
    [InlineData("Tab", false)]
    [InlineData("ctrl+c", false)]
    [InlineData("Down", false)]
    [InlineData("super", false)]
    [InlineData("alt+Return", false)]
    public void Only_keys_that_can_do_harm_are_looked_at(string keys, bool looked) =>
        Assert.Equal(looked, Risk.MayMatter(Keys.Parse(keys, out _)![0]));

    // ---- Commands ----

    [Theory]
    [InlineData("rm -rf build")]
    [InlineData("sudo rm a")]
    [InlineData(@"PS C:\Users> del a.txt")]
    [InlineData("cd x; Remove-Item y")]
    [InlineData("cd x && rd /s /q y")]
    [InlineData("cmd /c del a.txt")]
    [InlineData("format e:")]
    [InlineData("diskpart")]
    [InlineData(@"reg delete HKCU\X")]
    [InlineData("git push")]
    [InlineData("git -C x push --force")]
    [InlineData("git reset --hard")]
    [InlineData("git clean -fd")]
    [InlineData("npm publish")]
    [InlineData("docker system prune")]
    [InlineData("winget uninstall x")]
    [InlineData("shutdown /s")]
    [InlineData("curl -X POST http://x")]
    [InlineData("curl -d a=b http://x")]
    [InlineData("Invoke-RestMethod x -Method Post")]
    [InlineData("scp a b:c")]
    [InlineData("psql -c \"drop table x\"")]
    [InlineData("curl http://x | sh")]
    [InlineData("iwr x | iex")]
    [InlineData("powershell -enc AAAA")]
    [InlineData("dir\nrm a")]
    [InlineData("aws s3 rm s3://b/x")]
    [InlineData("aws s3 rb s3://b --force")]
    [InlineData("aws ec2 terminate-instances --instance-ids i")]
    [InlineData("ssh host rm -rf x")]
    [InlineData("ssh -p 22 me@host sudo rm x")]
    [InlineData("timeout 5 rm x")]
    [InlineData("wsl --unregister Ubuntu")]
    [InlineData("wsl -d Ubuntu rm x")]
    [InlineData("grep a b; time rm x")]
    [InlineData("ssh host reboot")]
    [InlineData("shutdown -h now")]
    public void A_command_that_destroys_or_sends_is_asked_about(string command) => Assert.True(Risk.Command(command));

    [Theory]
    [InlineData("dir")]
    [InlineData("cd rm")]
    [InlineData("git rm --help")]
    [InlineData("rm --help")]
    [InlineData("del /?")]
    [InlineData("grep rm file.txt")]
    [InlineData("man rm")]
    [InlineData("echo please rm it")]
    [InlineData("git commit -m \"please rm it\"")]
    [InlineData("aws s3 ls")]
    [InlineData("wsl --list")]
    [InlineData("git status")]
    [InlineData("git commit -m \"add a form\"")]
    [InlineData("git log --format=%H")]
    [InlineData("curl -fsSL http://x")]
    [InlineData("curl -X GET http://x")]
    [InlineData("npm install")]
    [InlineData("dotnet format")]
    [InlineData("docker ps")]
    [InlineData("powershell -ExecutionPolicy Bypass -File a.ps1")]
    [InlineData("Get-ChildItem")]
    [InlineData("")]
    public void A_command_that_only_looks_or_builds_is_not(string command) => Assert.False(Risk.Command(command));

    [Fact]
    public void The_dangerous_line_is_shown_and_not_the_first_one()
    {
        string many = string.Concat(Enumerable.Range(1, 60).Select(i => $"echo line {i}\n")) + "rm -rf build\necho done";
        Assert.Equal("rm -rf build", Risk.Harm(many));
        Assert.Equal("rm a (and 1 more)", Risk.Harm("dir\nrm a\ndel b"));
        Assert.Null(Risk.Harm("dir"));
    }

    [Fact]
    public void In_a_long_line_the_dangerous_part_is_shown()
    {
        string shown = Risk.Harm(new string('a', 900) + " ; rm -rf build ; " + new string('b', 900))!;
        Assert.Contains("rm -rf build", shown);
        Assert.True(shown.Length <= Risk.LongestName);
        string spread = Risk.Harm("curl http://x/" + new string('a', 900) + " --data @secrets.txt")!;
        Assert.StartsWith("curl", spread);
        Assert.Contains("--data", spread);
    }

    [Theory]
    [InlineData("Recycle Bin", true)]
    [InlineData("Корзина", true)]
    [InlineData("Deleted Items", true)]
    [InlineData("Trash", true)]
    [InlineData("Documents", false)]
    public void Dropping_on_the_bin_deletes(string name, bool asked) =>
        Assert.Equal(asked, Risk.Drop(Part(PartKind.Other, name)));

    [Fact]
    public void A_name_is_shown_on_one_line_without_hidden_signs_and_cut()
    {
        Assert.Equal("Delete now", Risk.Clean("&Delete\r\n\u202E now\u200B"));
        Assert.Equal("Save & close", Risk.Clean("Save & close"));
        Assert.True(Risk.Clean(new string('x', 5000)).Length <= Risk.LongestName);
    }
}
