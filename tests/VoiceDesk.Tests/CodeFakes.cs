using System.Threading.Channels;
using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

// Stand-ins for the files, the environment and the child process of the brain that runs on Claude Code.

/// <summary>Files kept in memory and an environment written by the test.</summary>
internal sealed class FakeHost : ICodeHost
{
    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["APPDATA"] = @"C:\People\Sam\AppData\Roaming",
        ["SystemRoot"] = @"C:\Windows",
        ["PATH"] = @"C:\Windows\System32",
    };

    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every write in order, so a test can see that a file was left alone.</summary>
    public List<string> Writes { get; } = new();

    public IReadOnlyDictionary<string, string> Environment => Variables;
    public bool FileExists(string path) => Files.ContainsKey(path);
    public string ReadText(string path) => Files[path];

    public void WriteText(string path, string text)
    {
        Writes.Add(path);
        Files[path] = text;
    }

    public void MakeFolder(string path) => Folders.Add(path);
}

/// <summary>A child that says what the test tells it to and keeps what it was told.</summary>
internal sealed class FakeChild : ICodeChild
{
    private readonly Channel<string?> _lines = Channel.CreateUnbounded<string?>();
    private readonly object _gate = new();
    private readonly List<string> _written = new();

    /// <summary>The account the child reports when it is asked whether it is ready.</summary>
    public string Account = Lines.PlanAccount;

    /// <summary>False: the child never says it is ready.</summary>
    public bool AnswersHello = true;

    /// <summary>True: an interrupt ends the running turn the way the real child does.</summary>
    public bool EndsTurnOnInterrupt = true;

    public bool Killed { get; private set; }
    public bool HasEnded => Killed;

    /// <summary>Everything written to the child so far.</summary>
    public IReadOnlyList<string> Written
    {
        get { lock (_gate) return _written.ToArray(); }
    }

    /// <summary>The user messages written to the child, without the control requests.</summary>
    public IReadOnlyList<string> Messages => Written.Where(line => line.Contains("\"type\":\"user\"")).ToArray();

    public int Interrupts => Written.Count(line => line.Contains("\"subtype\":\"interrupt\""));

    public void Write(string line)
    {
        if (Killed) throw new IOException("The child has ended.");
        lock (_gate) _written.Add(line);

        using var doc = System.Text.Json.JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.GetProperty("type").GetString() != "control_request") return;
        string id = root.GetProperty("request_id").GetString()!;
        string subtype = root.GetProperty("request").GetProperty("subtype").GetString()!;
        if (subtype == "initialize" && AnswersHello) Says(Lines.Hello(id, Account));
        if (subtype == "interrupt")
        {
            Says(Lines.Interrupted(id));
            if (EndsTurnOnInterrupt) Says(Lines.Aborted());
        }
    }

    public async ValueTask<string?> ReadAsync(CancellationToken stop) => await _lines.Reader.ReadAsync(stop);

    public void Kill()
    {
        if (Killed) return;
        Killed = true;
        _lines.Writer.TryWrite(null);
    }

    /// <summary>The child writes a line.</summary>
    public void Says(string line) => _lines.Writer.TryWrite(line);

    /// <summary>The child ends on its own.</summary>
    public void Dies()
    {
        Killed = true;
        _lines.Writer.TryWrite(null);
    }
}

/// <summary>Hands out fake children and keeps how each was started.</summary>
internal sealed class FakeLauncher : ICodeLauncher
{
    public List<CodePlan> Plans { get; } = new();
    public List<FakeChild> Children { get; } = new();

    /// <summary>Changes a child before it is handed out.</summary>
    public Action<FakeChild>? Setup;

    /// <summary>When set, starting a child fails with this.</summary>
    public Exception? Fails;

    public FakeChild Last => Children[^1];

    public ICodeChild Start(CodePlan plan)
    {
        if (Fails != null) throw Fails;
        Plans.Add(plan);
        var child = new FakeChild();
        Setup?.Invoke(child);
        Children.Add(child);
        return child;
    }
}

/// <summary>The lines of the child, as they were seen from the real one.</summary>
internal static class Lines
{
    public const string PlanAccount = """{"email":"sam@example.com","organization":"Sam's own","subscriptionType":"Claude Max","apiProvider":"firstParty"}""";
    public const string NoAccount = """{"tokenSource":"none","apiProvider":"firstParty"}""";

    /// <summary>A guess at what a child on a key reports: the real one was never started on a key.</summary>
    public const string KeyAccount = """{"apiKeySource":"ANTHROPIC_API_KEY","tokenSource":"none","apiProvider":"firstParty"}""";

    public static string Hello(string id, string account) =>
        $$"""{"type":"control_response","response":{"subtype":"success","request_id":"{{id}}","response":{"commands":[],"account":{{account}},"pid":16944,"claude_code_version":"2.1.358"} } }""";

    public static string Interrupted(string id) =>
        $$"""{"type":"control_response","response":{"subtype":"success","request_id":"{{id}}","response":{"still_queued":[]} } }""";

    public static string Init(string apiKeySource = "none", string tools = """["mcp__desk__act","mcp__desk__look"]""") =>
        $$"""{"type":"system","subtype":"init","cwd":"C:\\People\\Sam\\AppData\\Roaming\\VoiceDesk\\work","session_id":"cb4345af","tools":{{tools}},"mcp_servers":[{"name":"desk","status":"connected","source":"dynamic"}],"model":"claude-sonnet-5-6","permissionMode":"dontAsk","slash_commands":[],"apiKeySource":"{{apiKeySource}}","claude_code_version":"2.1.358"}""";

    private static string Usage(int input, int output, int read, int write) =>
        $$"""{"input_tokens":{{input}},"cache_creation_input_tokens":{{write}},"cache_read_input_tokens":{{read}},"cache_creation":{"ephemeral_5m_input_tokens":0,"ephemeral_1h_input_tokens":{{write}}},"output_tokens":{{output}},"service_tier":"standard"}""";

    public static string Text(string text, string message = "msg_1", int input = 2, int output = 5, int read = 0, int write = 0) =>
        $$"""{"type":"assistant","message":{"model":"claude-sonnet-5-6","id":"{{message}}","type":"message","role":"assistant","content":[{"type":"text","text":{{System.Text.Json.JsonSerializer.Serialize(text)}}}],"stop_reason":null,"usage":{{Usage(input, output, read, write)}}},"parent_tool_use_id":null,"session_id":"cb4345af"}""";

    public static string Thinking(string message = "msg_1", int input = 2, int output = 5, int read = 0, int write = 0) =>
        $$"""{"type":"assistant","message":{"model":"claude-sonnet-5-6","id":"{{message}}","type":"message","role":"assistant","content":[{"type":"thinking","thinking":"","signature":"CAQS"}],"stop_reason":null,"usage":{{Usage(input, output, read, write)}}},"parent_tool_use_id":null,"session_id":"cb4345af"}""";

    public static string ToolUse(string toolUse, string tool = "act", string input = "{}", string message = "msg_1", int tokensIn = 2, int output = 5, int read = 0, int write = 0) =>
        $$"""{"type":"assistant","message":{"model":"claude-sonnet-5-6","id":"{{message}}","type":"message","role":"assistant","content":[{"type":"tool_use","id":"{{toolUse}}","name":"mcp__desk__{{tool}}","input":{{input}},"caller":{"type":"direct"} }],"stop_reason":null,"usage":{{Usage(tokensIn, output, read, write)}}},"parent_tool_use_id":null,"session_id":"cb4345af"}""";

    /// <summary>The echo of a tool result, which the child writes after every call.</summary>
    public static string Echo(string toolUse) =>
        $$"""{"type":"user","message":{"role":"user","content":[{"tool_use_id":"{{toolUse}}","type":"tool_result","content":[{"type":"text","text":"1. left_click: OK"}]}]},"parent_tool_use_id":null,"session_id":"cb4345af"}""";

    public static string Done(string text, string stopReason = "end_turn", int input = 10, int output = 312, int read = 86915, int write = 28746) =>
        $$"""{"duration_api_ms":11078,"stop_reason":"{{stopReason}}","session_id":"cb4345af","total_cost_usd":0.12,"usage":{"input_tokens":{{input}},"cache_creation_input_tokens":{{write}},"cache_read_input_tokens":{{read}},"output_tokens":{{output}}},"terminal_reason":"completed","is_error":false,"num_turns":5,"subtype":"success","api_error_status":null,"result":{{System.Text.Json.JsonSerializer.Serialize(text)}},"type":"result","duration_ms":11500}""";

    /// <summary>The end of a turn that was interrupted.</summary>
    public static string Aborted() =>
        """{"duration_api_ms":5555,"stop_reason":"tool_use","session_id":"cb4345af","usage":{"input_tokens":8,"cache_creation_input_tokens":28902,"cache_read_input_tokens":69436,"output_tokens":491},"terminal_reason":"aborted_tools","is_error":true,"num_turns":6,"subtype":"error_during_execution","errors":["[ede_diagnostic] result_type=user last_content_type=n/a stop_reason=tool_use"],"type":"result","duration_ms":7788}""";

    /// <summary>What the child says to a prompt when nobody signed in to its profile.</summary>
    public static string NotSignedIn() =>
        """{"duration_api_ms":0,"stop_reason":"stop_sequence","session_id":"16f7f52a","total_cost_usd":0,"usage":{"input_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0,"output_tokens":0},"modelUsage":{},"terminal_reason":"api_error","is_error":true,"num_turns":1,"subtype":"success","api_error_status":null,"api_error":"no_credential","result":"Not logged in · Please run /login","type":"result","duration_ms":38}""";

    /// <summary>A guess at a refusal that is also marked as an error: no refusal was seen from the real child.</summary>
    public static string RefusedAsError() =>
        """{"duration_api_ms":900,"stop_reason":"refusal","session_id":"cb4345af","usage":{"input_tokens":3,"cache_creation_input_tokens":0,"cache_read_input_tokens":0,"output_tokens":1},"terminal_reason":"completed","is_error":true,"num_turns":1,"subtype":"success","result":"","type":"result","duration_ms":950}""";

    public static string Failed(string text) =>
        $$"""{"duration_api_ms":900,"stop_reason":"stop_sequence","session_id":"cb4345af","usage":{"input_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0,"output_tokens":0},"terminal_reason":"api_error","is_error":true,"num_turns":1,"subtype":"success","api_error_status":529,"api_error":"overloaded","result":{{System.Text.Json.JsonSerializer.Serialize(text)}},"type":"result","duration_ms":950}""";

    public const string HookStarted = """{"type":"system","subtype":"hook_started","hook_id":"c958d6da","hook_name":"SessionStart:startup","hook_event":"SessionStart","session_id":"cb4345af"}""";

    public const string RateLimit = """{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","resetsAt":1798380600,"rateLimitType":"five_hour"},"session_id":"cb4345af"}""";
}
