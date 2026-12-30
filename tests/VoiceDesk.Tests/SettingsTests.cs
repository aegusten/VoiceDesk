using System.Reflection;
using System.Text.Json;
using VoiceDesk.App;

namespace VoiceDesk.Tests;

/// <summary>Every test works in a folder of its own under the temp folder. The real settings file is never touched.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "VoiceDesk.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly string _bad;

    public SettingsTests()
    {
        Directory.CreateDirectory(_folder);
        _file = Path.Combine(_folder, "settings.json");
        _bad = Path.Combine(_folder, "settings.bad.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    private Settings LoadText(string text)
    {
        File.WriteAllText(_file, text);
        return Settings.Load(_file);
    }

    private static string AsJson(object value) => JsonSerializer.Serialize(value);

    private string[] FilesInFolder() => Directory.GetFileSystemEntries(_folder).Select(Path.GetFileName).Order().ToArray()!;

    // ---- defaults

    [Fact]
    public void The_defaults_are_the_agreed_ones()
    {
        var settings = new Settings();
        Assert.Equal("sonnet", settings.Model);
        Assert.Equal("low", settings.Effort);
        Assert.Equal(0x14, settings.TalkKey);
        Assert.Equal("Microsoft Zira Desktop", settings.VoiceEnglish);
        Assert.Equal("Microsoft Irina Desktop", settings.VoiceRussian);
        Assert.Equal("ggml-large-v3-turbo.bin", settings.SpeechModel);
        Assert.Equal(AsJson(new Options()), AsJson(settings.Options));
        Assert.Empty(settings.Options.NeverLook);
        Assert.Equal("", settings.Problem);
    }

    [Fact]
    public void A_missing_file_gives_the_defaults_and_writes_nothing()
    {
        Settings settings = Settings.Load(_file);
        Assert.Equal(AsJson(new Settings()), AsJson(settings));
        Assert.Equal("", settings.Problem);
        Assert.Empty(FilesInFolder());
    }

    [Fact]
    public void A_missing_folder_gives_the_defaults()
    {
        Settings settings = Settings.Load(Path.Combine(_folder, "not", "there", "settings.json"));
        Assert.Equal(AsJson(new Settings()), AsJson(settings));
        Assert.Equal("", settings.Problem);
    }

    // ---- round trip

    /// <summary>Gives every setting a value that is not its default, also the ones added later.</summary>
    private static void ChangeAll(object target)
    {
        foreach (PropertyInfo property in target.GetType().GetProperties().Where(p => p.CanWrite && p.SetMethod!.IsPublic))
        {
            object? now = property.GetValue(target);
            // Only two brain names are known, so this one cannot just get a word added.
            if (property.Name == nameof(Settings.Brain)) property.SetValue(target, "local");
            else if (now is int number) property.SetValue(target, number + 7);
            else if (now is double real) property.SetValue(target, real + 0.5);
            else if (now is bool flag) property.SetValue(target, !flag);
            else if (now is string text) property.SetValue(target, text + " changed");
            else if (now is List<string>) property.SetValue(target, new List<string> { "Зарплата", "Bank & Co <1>", "it's" });
            else if (now != null && property.PropertyType.IsClass) ChangeAll(now);
            else throw new InvalidOperationException($"This test does not know how to change {property.Name}.");
        }
    }

    /// <summary>Every single value in the JSON, by its path.</summary>
    private static Dictionary<string, string> Leaves(string json)
    {
        var leaves = new Dictionary<string, string>();
        using var doc = JsonDocument.Parse(json);
        Collect(doc.RootElement, "");
        return leaves;

        void Collect(JsonElement node, string path)
        {
            if (node.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty property in node.EnumerateObject()) Collect(property.Value, path + "/" + property.Name);
            else
                leaves[path] = node.GetRawText();
        }
    }

    [Fact]
    public void What_is_saved_comes_back_for_every_setting()
    {
        var saved = new Settings();
        ChangeAll(saved);
        saved.Save(_file);

        Settings loaded = Settings.Load(_file);

        Assert.Equal(AsJson(saved), AsJson(loaded));
        Assert.Equal("", loaded.Problem);
        Assert.Equal("sonnet changed", loaded.Model);
        Assert.Equal(1927, loaded.Options.LongestSide);
        Assert.Equal(new[] { "Зарплата", "Bank & Co <1>", "it's" }, loaded.Options.NeverLook);

        // Nothing came back as its default by accident.
        Dictionary<string, string> defaults = Leaves(AsJson(new Settings()));
        Dictionary<string, string> back = Leaves(AsJson(loaded));
        Assert.Equal(defaults.Keys.Order(), back.Keys.Order());
        Assert.All(back, leaf => Assert.NotEqual(defaults[leaf.Key], leaf.Value));
    }

    [Fact]
    public void Saving_twice_keeps_the_last_values()
    {
        var settings = new Settings { Model = "first" };
        settings.Save(_file);
        settings.Model = "second";
        settings.Save(_file);
        Assert.Equal("second", Settings.Load(_file).Model);
    }

    // ---- reading a file written by hand

    [Fact]
    public void Missing_fields_keep_their_defaults()
    {
        Settings settings = LoadText("""{"Model":"claude-haiku-5-5","Options":{"GlideMs":5}}""");

        var expected = new Settings { Model = "claude-haiku-5-5" };
        expected.Options.GlideMs = 5;
        Assert.Equal(AsJson(expected), AsJson(settings));
        Assert.Empty(settings.Options.NeverLook);
        Assert.Equal("", settings.Problem);
    }

    [Fact]
    public void An_empty_object_gives_the_defaults_without_a_problem()
    {
        Settings settings = LoadText("{}");
        Assert.Equal(AsJson(new Settings()), AsJson(settings));
        Assert.Equal("", settings.Problem);
        Assert.False(File.Exists(_bad));
    }

    [Fact]
    public void Unknown_fields_are_ignored()
    {
        Settings settings = LoadText("""
            {"Color":"blue","Model":"m","Nested":{"a":[1,2]},"Options":{"Nope":1,"GlideMs":3},"ApiKey":"must not be kept"}
            """);

        Assert.Equal("m", settings.Model);
        Assert.Equal(3, settings.Options.GlideMs);
        Assert.Equal("", settings.Problem);
        Assert.False(File.Exists(_bad));

        settings.Save(_file);
        Assert.DoesNotContain("must not be kept", File.ReadAllText(_file));
    }

    [Fact]
    public void Comments_and_trailing_commas_are_allowed()
    {
        Settings settings = LoadText("""
            {
              // The cheap model for a day of small jobs.
              "Model": "claude-haiku-5-5",
              /* hold F8 to talk */
              "TalkKey": 119,
              "Options": { "NeverLook": ["Bank",], },
            }
            """);

        Assert.Equal("claude-haiku-5-5", settings.Model);
        Assert.Equal(119, settings.TalkKey);
        Assert.Equal(new[] { "Bank" }, settings.Options.NeverLook);
        Assert.Equal("", settings.Problem);
        Assert.False(File.Exists(_bad));
    }

    [Fact]
    public void Field_names_may_be_written_in_any_case()
    {
        Settings settings = LoadText("""{"model":"m","TALKKEY":65,"options":{"glidems":4}}""");
        Assert.Equal(("m", 65, 4), (settings.Model, settings.TalkKey, settings.Options.GlideMs));
    }

    [Fact]
    public void A_file_saved_by_notepad_with_a_mark_at_its_start_is_read()
    {
        File.WriteAllText(_file, """{"Model":"Зарплата"}""", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal("Зарплата", Settings.Load(_file).Model);
        Assert.False(File.Exists(_bad));
    }

    // ---- a broken file

    [Theory]
    [InlineData("{ \"Model\": ")]
    [InlineData("this is not JSON")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    [InlineData("7")]
    [InlineData("{\"TalkKey\":\"caps\"}")]
    [InlineData("{\"Options\":5}")]
    [InlineData("{\"Options\":{\"NeverLook\":\"Bank\"}}")]
    [InlineData("{\"Model\":\"a\"} {\"Model\":\"b\"}")]
    public void A_broken_file_gives_the_defaults_and_is_kept_beside_it(string broken)
    {
        Settings settings = LoadText(broken);

        Assert.Equal(AsJson(new Settings()), AsJson(settings));
        Assert.Equal(broken, File.ReadAllText(_bad));
        Assert.Equal(broken, File.ReadAllText(_file));
        Assert.Equal(new[] { "settings.bad.json", "settings.json" }, FilesInFolder());
        Assert.Contains("settings.bad.json", settings.Problem);
    }

    [Fact]
    public void The_bad_file_keeps_the_newest_broken_text()
    {
        File.WriteAllText(_bad, "an older broken file");
        LoadText("a newer broken file");
        Assert.Equal("a newer broken file", File.ReadAllText(_bad));
    }

    [Fact]
    public void A_broken_file_under_another_name_is_still_kept_as_settings_bad_json()
    {
        string other = Path.Combine(_folder, "mine.json");
        File.WriteAllText(other, "broken");
        Settings.Load(other);
        Assert.Equal("broken", File.ReadAllText(_bad));
    }

    [Fact]
    public void A_good_file_is_not_copied_anywhere()
    {
        LoadText("""{"Model":"m"}""");
        Assert.Equal(new[] { "settings.json" }, FilesInFolder());
    }

    [Fact]
    public void A_broken_file_is_replaced_by_a_whole_one_on_the_next_save()
    {
        Settings settings = LoadText("{ broken");
        settings.Save(_file);
        Assert.Equal(AsJson(new Settings()), AsJson(Settings.Load(_file)));
        Assert.Equal("{ broken", File.ReadAllText(_bad));
    }

    // ---- a file that cannot be opened

    [Fact]
    public void A_file_held_by_another_program_gives_the_defaults_and_says_so()
    {
        File.WriteAllText(_file, """{"Model":"m"}""");
        using (new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Settings settings = Settings.Load(_file);
            Assert.Equal(AsJson(new Settings()), AsJson(settings));
            Assert.NotEqual("", settings.Problem);
        }
        Assert.False(File.Exists(_bad));
    }

    [Fact]
    public void A_folder_in_the_place_of_the_file_gives_the_defaults()
    {
        Directory.CreateDirectory(_file);
        Assert.Equal(AsJson(new Settings()), AsJson(Settings.Load(_file)));
    }

    // ---- values that would break another part

    [Theory]
    [InlineData("""{"Options":null}""")]
    [InlineData("""{"Options":{"NeverLook":null}}""")]
    [InlineData("""{"Model":null}""")]
    [InlineData("""{"Model":""}""")]
    [InlineData("""{"Model":"   "}""")]
    [InlineData("""{"Effort":null}""")]
    [InlineData("""{"Effort":""}""")]
    [InlineData("""{"VoiceEnglish":null}""")]
    [InlineData("""{"VoiceEnglish":" "}""")]
    [InlineData("""{"VoiceRussian":null}""")]
    [InlineData("""{"VoiceRussian":""}""")]
    [InlineData("""{"SpeechModel":null}""")]
    [InlineData("""{"SpeechModel":"\t"}""")]
    public void A_null_or_blank_value_falls_back_to_its_default(string json)
    {
        Settings settings = LoadText(json);
        Assert.Equal(AsJson(new Settings()), AsJson(settings));
        Assert.Equal("", settings.Problem);
    }

    [Fact]
    public void A_missing_never_look_list_gives_an_empty_list_and_never_null()
    {
        // Privacy rule 6 hangs on this list. A null must not switch it off.
        Assert.Empty(LoadText("""{"Options":{"NeverLook":null}}""").Options.NeverLook);
        Assert.Empty(LoadText("""{"Options":{}}""").Options.NeverLook);
        Assert.Empty(LoadText("""{"Options":null}""").Options.NeverLook);
    }

    [Fact]
    public void Never_look_words_are_trimmed_and_empty_ones_dropped()
    {
        // An empty word would be found in every window title.
        Settings settings = LoadText("""{"Options":{"NeverLook":["  Bank  ","","   ",null,"Payroll"]}}""");
        Assert.Equal(new[] { "Bank", "Payroll" }, settings.Options.NeverLook);
    }

    [Fact]
    public void An_empty_never_look_list_is_the_persons_own_choice()
    {
        Assert.Empty(LoadText("""{"Options":{"NeverLook":[]}}""").Options.NeverLook);
    }

    [Theory]
    [InlineData(0, 0x14)]
    [InlineData(-1, 0x14)]
    [InlineData(255, 0x14)]
    [InlineData(99999, 0x14)]
    [InlineData(1, 1)]
    [InlineData(254, 254)]
    [InlineData(0x77, 0x77)]
    public void A_talk_key_that_is_no_key_falls_back_to_caps_lock(int written, int expected)
    {
        Assert.Equal(expected, LoadText("{\"TalkKey\":" + written + "}").TalkKey);
    }

    public static IEnumerable<object[]> NumbersInOptions() =>
        typeof(Options).GetProperties().Where(p => p.PropertyType == typeof(int)).Select(p => new object[] { p.Name });

    [Theory]
    [MemberData(nameof(NumbersInOptions))]
    public void A_negative_number_falls_back_to_its_default(string name)
    {
        PropertyInfo property = typeof(Options).GetProperty(name)!;
        Settings settings = LoadText("{\"Options\":{\"" + name + "\":-1}}");
        Assert.Equal(property.GetValue(new Options()), property.GetValue(settings.Options));
    }

    [Fact]
    public void Zero_stays_zero_where_it_means_something()
    {
        Settings settings = LoadText("""{"Options":{"GlideMs":0,"AfterActionMs":0,"QuietMs":0}}""");
        Assert.Equal((0, 0, 0), (settings.Options.GlideMs, settings.Options.AfterActionMs, settings.Options.QuietMs));
    }

    [Fact]
    public void Fewer_than_one_round_falls_back_to_the_default()
    {
        Assert.Equal(40, LoadText("""{"Options":{"MostRounds":0}}""").Options.MostRounds);
        Assert.Equal(1, LoadText("""{"Options":{"MostRounds":1}}""").Options.MostRounds);
    }

    // ---- the saved file

    [Fact]
    public void The_saved_file_is_indented_and_readable_in_any_alphabet()
    {
        var settings = new Settings();
        settings.Options.NeverLook = new List<string> { "Зарплата", "R&D <plans>" };
        settings.Save(_file);

        string text = File.ReadAllText(_file);
        Assert.Contains("\n  \"Model\": \"sonnet\"", text.ReplaceLineEndings("\n"));
        Assert.Contains("Зарплата", text);
        Assert.Contains("R&D <plans>", text);
        Assert.False(text.StartsWith('\uFEFF'), "No mark at the start: other tools trip over it.");
    }

    [Fact]
    public void The_saved_file_holds_only_the_settings_and_no_secret()
    {
        new Settings().Save(_file);

        using var doc = JsonDocument.Parse(File.ReadAllText(_file));
        Assert.Equal(
            new[] { "Brain", "Effort", "Local", "Model", "Options", "SpeechCard", "SpeechModel", "SpeechOnGraphicsCard", "TalkKey", "TalkOver", "Voice", "VoiceEnglish", "VoiceRussian", "VoiceSpeed" },
            doc.RootElement.EnumerateObject().Select(p => p.Name).Order());

        var names = new List<string>();
        Names(doc.RootElement);
        Assert.All(names, name =>
        {
            foreach (string secret in new[] { "secret", "password", "apikey", "api_key", "credential" })
                Assert.DoesNotContain(secret, name, StringComparison.OrdinalIgnoreCase);
            // A count of tokens (ContextTokens, AnswerTokens) is a size. A token on its own would be a secret.
            if (!name.EndsWith("Tokens", StringComparison.Ordinal))
                Assert.DoesNotContain("token", name, StringComparison.OrdinalIgnoreCase);
        });

        void Names(JsonElement node)
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            foreach (JsonProperty property in node.EnumerateObject())
            {
                names.Add(property.Name);
                Names(property.Value);
            }
        }
    }

    [Fact]
    public void A_save_leaves_one_whole_file_and_no_temp_file()
    {
        new Settings().Save(_file);
        Assert.Equal(new[] { "settings.json" }, FilesInFolder());
        Assert.Equal(AsJson(new Settings()), AsJson(Settings.Load(_file)));
    }

    [Fact]
    public void A_save_replaces_a_longer_older_file_whole()
    {
        File.WriteAllText(_file, "{\"Model\":\"" + new string('x', 20000) + "\"}");
        new Settings().Save(_file);

        string text = File.ReadAllText(_file);
        Assert.DoesNotContain("xxx", text);
        Assert.Equal(AsJson(new Settings()), AsJson(Settings.Load(_file)));
        Assert.Equal(new[] { "settings.json" }, FilesInFolder());
    }

    [Fact]
    public void A_temp_file_left_by_a_crashed_save_does_no_harm()
    {
        File.WriteAllText(_file + ".tmp", "half a fi");
        new Settings { Model = "m" }.Save(_file);
        Assert.Equal(new[] { "settings.json" }, FilesInFolder());
        Assert.Equal("m", Settings.Load(_file).Model);
    }

    [Fact]
    public void A_save_that_fails_leaves_the_older_file_as_it_was()
    {
        // The new text goes to a temp file first. Here that step cannot work, so the real file must stay untouched.
        File.WriteAllText(_file, """{"Model":"kept"}""");
        Directory.CreateDirectory(_file + ".tmp");

        Assert.ThrowsAny<Exception>(() => new Settings { Model = "new" }.Save(_file));

        Assert.Equal("""{"Model":"kept"}""", File.ReadAllText(_file));
    }

    [Fact]
    public void A_save_makes_the_folder_when_it_is_missing()
    {
        string deep = Path.Combine(_folder, "a", "b", "settings.json");
        new Settings { Model = "m" }.Save(deep);
        Assert.Equal("m", Settings.Load(deep).Model);
    }

    // ---- which file

    [Fact]
    public void The_environment_names_another_file_and_without_it_the_file_is_in_app_data()
    {
        string? before = Environment.GetEnvironmentVariable(Settings.FileVariable);
        try
        {
            Environment.SetEnvironmentVariable(Settings.FileVariable, _file);
            Assert.Equal(_file, Settings.FilePath);

            new Settings { Model = "through the environment" }.Save();
            Assert.Equal(new[] { "settings.json" }, FilesInFolder());
            Assert.Equal("through the environment", Settings.Load().Model);

            foreach (string? none in new[] { null, "", "   " })
            {
                Environment.SetEnvironmentVariable(Settings.FileVariable, none);
                Assert.Equal(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoiceDesk", "settings.json"),
                    Settings.FilePath);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(Settings.FileVariable, before);
        }
    }
}
