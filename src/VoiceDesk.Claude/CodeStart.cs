using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VoiceDesk.Claude;

/// <summary>Something the person has to know or do before the brain can work. The message is for them.</summary>
public sealed class CodeProblem : Exception
{
    public CodeProblem(string message) : base(message) { }
}

/// <summary>What the person may choose about the brain that runs on Claude Code.</summary>
public sealed class CodeOptions
{
    /// <summary>The model, by its short or full name: haiku is the fastest, sonnet reads the screen better.</summary>
    public string Model { get; set; } = "sonnet";

    /// <summary>How hard the model thinks: low, medium, high, xhigh or max. Low is the fastest.</summary>
    public string Effort { get; set; } = "low";

    /// <summary>The claude program. Empty: it is looked for in the usual places.</summary>
    public string Exe { get; set; } = "";
}

/// <summary>The files and the environment of this PC, behind a seam so that tests touch neither.</summary>
public interface ICodeHost
{
    /// <summary>The environment variables of this process.</summary>
    IReadOnlyDictionary<string, string> Environment { get; }

    bool FileExists(string path);
    string ReadText(string path);
    void WriteText(string path, string text);
    void MakeFolder(string path);
}

/// <summary>Everything needed to start one child: the program, its command line, its whole environment and its folder.</summary>
public sealed record CodePlan(
    string Exe,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string WorkFolder);

/// <summary>
/// Gets one start of the child ready: the folders, the files and the command line. The child runs in a
/// profile folder of its own, so the rules, the memory and the chats of the person's own Claude Code
/// are never loaded and never touched.
/// </summary>
public static class CodeStart
{
    /// <summary>Chats are kept this many days, which is for good. Claude Code deletes them after 30 when nothing is set.</summary>
    public const int KeepDays = 100000;

    private static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>The folder VoiceDesk keeps for itself.</summary>
    public static string Home(ICodeHost host) =>
        host.Environment.TryGetValue("APPDATA", out string? appData) && !string.IsNullOrWhiteSpace(appData)
            ? Path.Combine(appData, "VoiceDesk")
            : throw new CodeProblem("The APPDATA folder of this PC is not known, so the brain has no place for its files.");

    /// <summary>The profile folder of the child. The person signs in to it once.</summary>
    public static string Profile(ICodeHost host) => Path.Combine(Home(host), "claude");

    /// <summary>The one command the person runs, in PowerShell, to sign the profile folder in to their plan.</summary>
    public static string SignInCommand(string profile) =>
        $"$env:CLAUDE_CONFIG_DIR='{profile}'; $env:ANTHROPIC_API_KEY=$null; claude auth login --claudeai";

    /// <summary>
    /// Checks everything and writes the files of this start. Throws a <see cref="CodeProblem"/> before
    /// anything is written when the child must not be started.
    /// </summary>
    public static CodePlan Prepare(ICodeHost host, CodeOptions options, string serverUrl, string token)
    {
        string home = Home(host);
        string profile = Path.Combine(home, "claude");
        string work = Path.Combine(home, "work");
        string run = Path.Combine(home, "code");
        string serverFile = Path.Combine(run, "mcp.json");
        string settingsFile = Path.Combine(run, "settings.json");
        string promptFile = Path.Combine(run, "prompt.txt");
        string profileSettings = Path.Combine(profile, "settings.json");

        if (!Regex.IsMatch(options.Model ?? "", @"^[A-Za-z0-9][A-Za-z0-9._\-\[\]]*$"))
            throw new CodeProblem($"\"{options.Model}\" is not the name of a model. Use a name like sonnet or haiku.");
        if (!Efforts.Contains(options.Effort))
            throw new CodeProblem($"\"{options.Effort}\" is not an effort. Use low, medium, high, xhigh or max.");
        string exe = FindExe(host, options);

        // Before any start, so that the child never runs with the cleanup of 30 days.
        string? kept = host.FileExists(profileSettings) ? KeepHistory(host.ReadText(profileSettings), profileSettings) : KeepHistory(null, profileSettings);

        host.MakeFolder(profile);
        host.MakeFolder(work);
        host.MakeFolder(run);
        if (kept != null) host.WriteText(profileSettings, kept);
        host.WriteText(settingsFile, $$"""{"cleanupPeriodDays":{{KeepDays}}}""");
        host.WriteText(promptFile, CodePrompt.Text);
        host.WriteText(serverFile, ServerFile(serverUrl, token));

        string[] arguments =
        [
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--verbose",
            "--mcp-config", serverFile,
            "--strict-mcp-config",
            // No tool of Claude Code itself: no shell, no files, no web. Only the two tools of our own server.
            "--tools", "",
            "--allowedTools", "mcp__desk__*",
            "--permission-mode", "dontAsk",
            "--permission-prompts", "none",
            "--system-prompt-file", promptFile,
            "--disable-slash-commands",
            "--no-session-persistence",
            "--settings", settingsFile,
            "--model", options.Model!,
            "--effort", options.Effort,
        ];

        return new CodePlan(exe, arguments, ChildEnvironment(host.Environment, profile), work);
    }

    /// <summary>
    /// The environment of the child: ours without anything that belongs to another Claude. A key of
    /// another tool would make the child bill that key instead of using the plan sign-in.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ChildEnvironment(IReadOnlyDictionary<string, string> ours, string profile)
    {
        var child = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in ours)
        {
            bool foreign = name.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase);
            if (foreign && !name.Equals("CLAUDE_CODE_GIT_BASH_PATH", StringComparison.OrdinalIgnoreCase)) continue;
            child[name] = value;
        }

        child["CLAUDE_CONFIG_DIR"] = profile;

        // A call is held open while the actions run, and for as long as the person has taken over.
        child["MCP_TOOL_TIMEOUT"] = "86400000";
        child["MCP_TIMEOUT"] = "30000";

        // The program on this PC is the person's own. A child of VoiceDesk does not replace it.
        child["DISABLE_AUTOUPDATER"] = "1";
        return child;
    }

    /// <summary>
    /// The settings of the profile folder with the number of days that keeps every chat. Gives the new
    /// text, or null when the file is fine as it is. Settings that cannot be read are never overwritten.
    /// </summary>
    public static string? KeepHistory(string? settings, string path)
    {
        if (settings == null) return new JsonObject { ["cleanupPeriodDays"] = KeepDays }.ToJsonString(Indented);

        JsonObject? all;
        try
        {
            all = JsonNode.Parse(settings, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch (JsonException)
        {
            all = null;
        }

        if (all == null)
            throw new CodeProblem($"The settings file {path} cannot be read. It was left alone and the brain was not started. Fix or remove the file.");

        if (all["cleanupPeriodDays"] is JsonValue days && days.TryGetValue(out double given) && given >= KeepDays) return null;

        all["cleanupPeriodDays"] = KeepDays;
        return all.ToJsonString(Indented);
    }

    private static string ServerFile(string url, string token) => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            ["desk"] = new JsonObject
            {
                ["type"] = "http",
                ["url"] = url,
                ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + token },
            },
        },
    }.ToJsonString();

    /// <summary>
    /// The program itself, not the small script npm puts in front of it: the child must be ours to end.
    /// </summary>
    private static string FindExe(ICodeHost host, CodeOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Exe)) return options.Exe;

        var places = new List<string>();
        if (host.Environment.TryGetValue("APPDATA", out string? appData))
            places.Add(Path.Combine(appData, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"));
        if (host.Environment.TryGetValue("USERPROFILE", out string? user))
            places.Add(Path.Combine(user, ".local", "bin", "claude.exe"));
        if (host.Environment.TryGetValue("PATH", out string? path))
            places.AddRange(path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(folder => Path.Combine(folder, "claude.exe")));

        return places.FirstOrDefault(host.FileExists)
            ?? throw new CodeProblem("Claude Code was not found on this PC. Install it, or name the claude.exe file in the settings.");
    }
}
