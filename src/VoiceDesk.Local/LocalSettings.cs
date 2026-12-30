namespace VoiceDesk.Local;

/// <summary>Where the model on this PC lives and how much room it gets.</summary>
public sealed class LocalSettings
{
    /// <summary>The names of the files as they are downloaded.</summary>
    public const string RunnerFile = "llama-server.exe",
        ModelFile = "GUI-Owl-1.5-8B-Instruct.Q4_K_M.gguf",
        VisionFile = "GUI-Owl-1.5-8B-Instruct.mmproj-Q8_0.gguf";

    /// <summary>The program that runs the model: llama-server.exe from llama.cpp.</summary>
    public string Runner { get; set; } = "";

    /// <summary>The model file (.gguf).</summary>
    public string Model { get; set; } = "";

    /// <summary>The file that lets the model see pictures (mmproj .gguf).</summary>
    public string Vision { get; set; } = "";

    /// <summary>
    /// Room for the whole conversation, in tokens. Always passed to the program: the model file itself
    /// asks for 32768, which would cost several GB of graphics memory for room that is never used.
    /// </summary>
    public int ContextTokens { get; set; } = 8192;

    /// <summary>How many layers of the model go on the graphics card. 99 means all of them.</summary>
    public int GpuLayers { get; set; } = 99;

    /// <summary>More arguments for the program, passed as they are.</summary>
    public List<string> MoreArguments { get; set; } = new();

    /// <summary>The most tokens one answer may have.</summary>
    public int AnswerTokens { get; set; } = 400;

    /// <summary>0 makes the model give the same answer to the same picture.</summary>
    public double Temperature { get; set; }

    /// <summary>
    /// How many of the newest pictures the model still sees, with what it said between them. Each
    /// costs about 2000 tokens at 1920 x 1080. What is older stays only as one line in the list of steps.
    /// </summary>
    public int KeepPictures { get; set; } = 2;

    /// <summary>
    /// The most steps the list keeps, and the most letters in them. The letters are what keeps a full
    /// request inside the room: rules about 1500 tokens, two pictures about 4100, the answer 400,
    /// which leaves about 2000 for the steps, and Russian text costs a token for every two letters.
    /// </summary>
    public int MostSteps { get; set; } = 30;
    public int MostChars { get; set; } = 3000;

    /// <summary>How long loading the model may take, and how long one answer may take.</summary>
    public double StartSeconds { get; set; } = 180;
    public double AnswerSeconds { get; set; } = 120;

    /// <summary>The settings for a folder laid out like the project: tools\llama for the program, models for the two files.</summary>
    public static LocalSettings In(string folder) => new()
    {
        Runner = Path.Combine(folder, "tools", "llama", RunnerFile),
        Model = Path.Combine(folder, "models", ModelFile),
        Vision = Path.Combine(folder, "models", VisionFile),
    };

    /// <summary>What is missing to start the model, in plain words. Null when all three files are there.</summary>
    public string? Missing(Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        return Check(Runner, "the model program (llama-server.exe)", nameof(Runner))
            ?? Check(Model, "the model file", nameof(Model))
            ?? Check(Vision, "the model's vision file", nameof(Vision));

        string? Check(string path, string what, string setting) =>
            string.IsNullOrWhiteSpace(path) ? $"The brain on this PC is not set up: no path is set for {what}. It is \"{setting}\" in the settings."
            : !exists(path) ? $"The brain on this PC cannot start: {what} was not found at {path}."
            : null;
    }
}
