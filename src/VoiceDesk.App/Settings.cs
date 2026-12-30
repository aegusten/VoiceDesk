using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoiceDesk.Core;
using VoiceDesk.Local;

namespace VoiceDesk.App;

/// <summary>
/// What the person may change without touching code, kept in one file they can open in Notepad.
/// No secret is ever kept here, and no key is read: the Claude brain uses a sign-in the person does once.
/// </summary>
public sealed class Settings
{
    /// <summary>Names another settings file. The tests use it so they never touch the real one.</summary>
    public const string FileVariable = "VOICEDESK_SETTINGS_FILE";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        // The file is written by hand too, so it may hold notes and a comma too many.
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        // Keeps Russian words and signs like & readable. The file is never put into a web page.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public Options Options { get; set; } = new();

    /// <summary>Which brain does the thinking: "code" is Claude through Claude Code, "local" is the model on this PC.</summary>
    public string Brain { get; set; } = "code";

    /// <summary>The model and the effort of the Claude brain. "haiku" is faster and less sure than "sonnet".</summary>
    public string Model { get; set; } = "sonnet";

    public string Effort { get; set; } = "low";

    /// <summary>The model on this PC. Paths left empty mean the usual places: tools\llama and models.</summary>
    public LocalSettings Local { get; set; } = new();

    /// <summary>The Windows key number of the Talk key. 0x14 is Caps Lock.</summary>
    public int TalkKey { get; set; } = 0x14;

    /// <summary>
    /// The natural voice, 1 to 10: 1 to 5 are women, 6 to 10 are men. 0 means the plain Windows voices, which
    /// also speak when the natural one cannot. Its files are in models\voice\supertonic.
    /// </summary>
    public int Voice { get; set; } = 1;

    /// <summary>
    /// True lets the person interrupt by talking while VoiceDesk speaks. It needs a microphone from which
    /// Windows takes the sound of the loudspeaker out. Without that VoiceDesk could hear itself.
    /// </summary>
    public bool TalkOver { get; set; }

    /// <summary>How fast it speaks. 1 is the usual speed.</summary>
    public double VoiceSpeed { get; set; } = 1;

    public string VoiceEnglish { get; set; } = "Microsoft Zira Desktop";

    public string VoiceRussian { get; set; } = "Microsoft Irina Desktop";

    /// <summary>The file name of the speech model in the models folder.</summary>
    public string SpeechModel { get; set; } = "ggml-large-v3-turbo.bin";

    /// <summary>Speech is turned into text on the graphics card. Off means the processor, which takes many seconds.</summary>
    public bool SpeechOnGraphicsCard { get; set; } = true;

    /// <summary>Which graphics card, counted from 0, when the PC has more than one.</summary>
    public int SpeechCard { get; set; }

    /// <summary>Why the file was not used, in plain words for the person. Empty when all went well.</summary>
    [JsonIgnore]
    public string Problem { get; private set; } = "";

    /// <summary>The file named by the environment, or else the one in the person's AppData folder.</summary>
    public static string FilePath
    {
        get
        {
            string? named = Environment.GetEnvironmentVariable(FileVariable);
            return !string.IsNullOrWhiteSpace(named)
                ? named
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoiceDesk", "settings.json");
        }
    }

    /// <summary>Never throws: VoiceDesk must start even when the file is gone, broken or held by another program.</summary>
    public static Settings Load() => Load(FilePath);

    /// <summary>Throws when the file cannot be written, so the caller can tell the person.</summary>
    public void Save() => Save(FilePath);

    internal static Settings Load(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path)) return new Settings();
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Settings { Problem = "The settings file could not be opened, so the defaults are used." };
        }

        try
        {
            if (JsonSerializer.Deserialize<Settings>(text, Json) is { } read) return read.Mended();
        }
        catch (JsonException)
        {
        }

        // The person's text is kept, because the next save writes a whole new file over it.
        string bad = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "settings.bad.json");
        try
        {
            File.Copy(path, bad, overwrite: true);
            return new Settings { Problem = "The settings file could not be read as JSON. It was kept as settings.bad.json and the defaults are used." };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Settings { Problem = "The settings file could not be read as JSON, so the defaults are used." };
        }
    }

    internal void Save(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // First a temp file beside it, then one swap: a crash in the middle leaves the old file whole.
        string temp = full + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, Json) + Environment.NewLine));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, full, overwrite: true);
    }

    /// <summary>
    /// Puts the default back where the file holds a value no part can work with, so a slip of the
    /// hand in the file never stops VoiceDesk or switches a rule off.
    /// </summary>
    private Settings Mended()
    {
        var fresh = new Settings();

        Options ??= fresh.Options;
        foreach (PropertyInfo number in typeof(Options).GetProperties().Where(p => p.PropertyType == typeof(int)))
            if ((int)number.GetValue(Options)! < 0) number.SetValue(Options, number.GetValue(fresh.Options));
        if (Options.MostRounds < 1) Options.MostRounds = fresh.Options.MostRounds;

        // A null list must not mean "look at everything", and an empty word would be found in every window title.
        Options.NeverLook = Options.NeverLook == null
            ? fresh.Options.NeverLook
            : Options.NeverLook.Where(word => !string.IsNullOrWhiteSpace(word)).Select(word => word.Trim()).ToList();

        Brain = (Brain ?? "").Trim().ToLowerInvariant();
        if (Brain is not ("code" or "local")) Brain = fresh.Brain;
        Local ??= fresh.Local;
        if (Voice is < 0 or > 10) Voice = fresh.Voice;
        if (!(VoiceSpeed is >= 0.5 and <= 2)) VoiceSpeed = fresh.VoiceSpeed;
        if (SpeechCard < 0) SpeechCard = fresh.SpeechCard;
        if (string.IsNullOrWhiteSpace(Model)) Model = fresh.Model;
        if (string.IsNullOrWhiteSpace(Effort)) Effort = fresh.Effort;
        if (TalkKey is < 1 or > 254) TalkKey = fresh.TalkKey;
        if (string.IsNullOrWhiteSpace(VoiceEnglish)) VoiceEnglish = fresh.VoiceEnglish;
        if (string.IsNullOrWhiteSpace(VoiceRussian)) VoiceRussian = fresh.VoiceRussian;
        if (string.IsNullOrWhiteSpace(SpeechModel)) SpeechModel = fresh.SpeechModel;
        return this;
    }
}
