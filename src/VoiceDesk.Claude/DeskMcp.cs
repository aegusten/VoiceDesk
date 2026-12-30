using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using VoiceDesk.Core;

namespace VoiceDesk.Claude;

/// <summary>One action of a group, by its name, with the rest of what the brain sent for it.</summary>
public sealed record DeskAction(string Name, IReadOnlyDictionary<string, JsonElement> Input);

/// <summary>
/// One call of the child: act with its group of actions, look with none, or draw or clear with one
/// action of the same name that carries the input of the call.
/// </summary>
public sealed record DeskCall(string Tool, string? ToolUseId, IReadOnlyList<DeskAction> Actions);

/// <summary>What goes back to the child for one call: lines of text, then pictures.</summary>
public sealed record DeskResult(string Text, IReadOnlyList<Picture> Pictures);

/// <summary>One request to the server, without the web server around it.</summary>
internal sealed record McpAsk(string Method, string Path, string? Authorization, string? Origin, string? Host, string Body);

/// <summary>The answer: a status and, when there is one, a JSON body.</summary>
internal sealed record McpReply(int Status, string? Json);

/// <summary>
/// The small server inside VoiceDesk that gives Claude Code its eyes and hands: the tools act, look, draw
/// and clear, spoken as MCP over HTTP on this PC only. It hands out the mouse and the keyboard, so it takes only
/// requests that carry the token of the running child, and none that come from a web page.
/// </summary>
public sealed class DeskMcp : IAsyncDisposable
{
    /// <summary>The most actions one group may hold. Far more than a careful brain plans without a look.</summary>
    public const int MostActions = 50;

    public static readonly IReadOnlyList<string> Actions =
    [
        "screenshot", "zoom", "left_click", "right_click", "middle_click", "double_click", "triple_click",
        "left_click_drag", "mouse_move", "left_mouse_down", "left_mouse_up", "cursor_position", "scroll",
        "type", "key", "hold_key", "wait",
    ];

    private static readonly JsonNode Tools = JsonNode.Parse("""
        [
          {
            "name": "act",
            "description": "Carries out a group of mouse and keyboard actions on the person's screen, in order. Gives back one line per action and then a fresh picture of the screen. When an action fails, the ones after it are not carried out. Points are pixels of the last picture you were given: x from the left edge, y from the top edge.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "actions": {
                  "type": "array",
                  "minItems": 1,
                  "items": {
                    "type": "object",
                    "properties": {
                      "action": {
                        "type": "string",
                        "enum": [],
                        "description": "screenshot: a fresh picture. zoom: a closer picture of region. left_click, right_click, middle_click, double_click, triple_click: click at coordinate, and text may name keys to hold meanwhile, like ctrl or shift. left_click_drag: drag from start_coordinate to coordinate. mouse_move: move to coordinate. left_mouse_down, left_mouse_up: press or let go of the left button. cursor_position: tells where the mouse is. scroll: turn the wheel at coordinate by scroll_amount notches in scroll_direction. type: type text. key: press the key or keys in text, like Return, ctrl+s, alt+Tab or super, repeat times. hold_key: hold the keys in text for duration seconds. wait: wait duration seconds."
                      },
                      "coordinate": { "type": "array", "items": { "type": "integer" }, "minItems": 2, "maxItems": 2, "description": "A point: [x, y]." },
                      "start_coordinate": { "type": "array", "items": { "type": "integer" }, "minItems": 2, "maxItems": 2, "description": "Where a drag starts: [x, y]." },
                      "region": { "type": "array", "items": { "type": "integer" }, "minItems": 4, "maxItems": 4, "description": "The area to zoom into: [left, top, right, bottom]." },
                      "text": { "type": "string" },
                      "scroll_direction": { "type": "string", "enum": ["up", "down", "left", "right"] },
                      "scroll_amount": { "type": "integer" },
                      "repeat": { "type": "integer" },
                      "duration": { "type": "number", "description": "Seconds." }
                    },
                    "required": ["action"]
                  }
                }
              },
              "required": ["actions"]
            }
          },
          {
            "name": "look",
            "description": "Gives a fresh picture of the whole screen and does nothing else.",
            "inputSchema": { "type": "object", "properties": {} }
          },
          {
            "name": "draw"
          },
          {
            "name": "clear",
            "description": "Wipes everything you drew on the person's screen. A new drawing replaces the old one by itself, so call this only when the person wants the drawing gone or it no longer fits the screen.",
            "inputSchema": { "type": "object", "properties": {} }
          }
        ]
        """)!;

    static DeskMcp()
    {
        var names = (JsonArray)Tools[0]!["inputSchema"]!["properties"]!["actions"]!["items"]!["properties"]!["action"]!["enum"]!;
        foreach (string name in Actions) names.Add(name);

        // What a drawing is stands in one place, next to the code that reads it.
        JsonNode draw = Tools.AsArray().Single(tool => (string?)tool!["name"] == "draw")!;
        draw["description"] = Shapes.ToolDescription;
        draw["inputSchema"] = JsonNode.Parse(Shapes.ToolInputSchema);
    }

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _open = new();
    private volatile string _token = "";
    private WebApplication? _app;

    /// <summary>
    /// Called for every call of a tool. The call stays open until the task ends. The token fires when
    /// the child gave the call up, so that nobody waits for an answer that has nowhere to go.
    /// </summary>
    public Func<DeskCall, CancellationToken, Task<DeskResult>>? OnCall { get; set; }

    /// <summary>The token the child must send. Empty until the first one is made, and then nobody gets in.</summary>
    internal string Token => _token;

    /// <summary>The port on this PC, once the server is started.</summary>
    public int Port { get; private set; }

    public string Url => $"http://127.0.0.1:{Port}/mcp";

    /// <summary>Makes a fresh random token for the next child. The one before it stops working at once.</summary>
    public string NewToken() => _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Starts listening on a free port of this PC. Other PCs cannot reach it.</summary>
    public async Task StartAsync(CancellationToken stop = default)
    {
        if (_app != null) return;

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0);
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
        });

        WebApplication app = builder.Build();
        app.Run(ServeAsync);
        await app.StartAsync(stop);
        Port = new Uri(app.Urls.First()).Port;
        _app = app;
    }

    private async Task ServeAsync(HttpContext context)
    {
        HttpRequest request = context.Request;
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
            body = await reader.ReadToEndAsync(context.RequestAborted);

        var ask = new McpAsk(
            request.Method,
            request.Path.Value ?? "",
            request.Headers.TryGetValue("Authorization", out var authorization) ? authorization.ToString() : null,
            request.Headers.TryGetValue("Origin", out var origin) ? origin.ToString() : null,
            request.Host.Value,
            body);

        McpReply reply = await HandleAsync(ask, context.RequestAborted);
        if (context.RequestAborted.IsCancellationRequested) return;

        context.Response.StatusCode = reply.Status;
        if (reply.Status == 405) context.Response.Headers.Allow = "POST";
        if (reply.Json == null) return;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(reply.Json, context.RequestAborted);
    }

    /// <summary>Answers one request. <paramref name="gone"/> fires when the one who asked hung up.</summary>
    internal async Task<McpReply> HandleAsync(McpAsk ask, CancellationToken gone)
    {
        if (ask.Path != "/mcp") return new McpReply(404, null);

        // A browser adds Origin to what a web page sends. The child never does. This comes first, so
        // that a page learns nothing, not even whether its token was right.
        if (ask.Origin != null) return new McpReply(403, null);
        if (ask.Host != null && ask.Host != $"127.0.0.1:{Port}" && ask.Host != $"localhost:{Port}") return new McpReply(403, null);
        if (!TokenFits(ask.Authorization)) return new McpReply(401, null);
        if (ask.Method != "POST") return new McpReply(405, null);

        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(ask.Body);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new McpReply(400, Error(null, -32700, "Parse error"));
        }

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("method", out JsonElement methodName)
            || methodName.ValueKind != JsonValueKind.String)
            return new McpReply(400, Error(null, -32600, "Invalid Request"));

        string method = methodName.GetString()!;
        root.TryGetProperty("params", out JsonElement parameters);

        if (!root.TryGetProperty("id", out JsonElement id))
        {
            // A notice: nothing goes back. Only one matters: the child gave a call up.
            if (method == "notifications/cancelled"
                && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("requestId", out JsonElement offId)
                && _open.TryGetValue(offId.GetRawText(), out CancellationTokenSource? off))
                Cancel(off);
            return new McpReply(202, null);
        }

        switch (method)
        {
            case "initialize":
                string version = parameters.ValueKind == JsonValueKind.Object
                    && parameters.TryGetProperty("protocolVersion", out JsonElement asked)
                    && asked.ValueKind == JsonValueKind.String
                        ? asked.GetString()!
                        : "2025-06-18";
                return Ok(id, new JsonObject
                {
                    ["protocolVersion"] = version,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "desk", ["version"] = "0.1.0" },
                });

            case "ping":
                return Ok(id, new JsonObject());

            case "tools/list":
                return Ok(id, new JsonObject { ["tools"] = Tools.DeepClone() });

            case "tools/call":
                return await CallAsync(id, parameters, gone);

            default:
                return new McpReply(200, Error(id, -32601, "Method not found"));
        }
    }

    private async Task<McpReply> CallAsync(JsonElement id, JsonElement parameters, CancellationToken gone)
    {
        string tool = parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("name", out JsonElement name)
            && name.ValueKind == JsonValueKind.String
                ? name.GetString()!
                : "";
        if (tool is not ("act" or "look" or "draw" or "clear")) return new McpReply(200, Error(id, -32602, "Unknown tool"));

        var actions = new List<DeskAction>();
        if (tool == "act" && ReadActions(parameters, actions) is string wrong)
            return Ok(id, Result($"Nothing was carried out. {wrong}", [], failed: true));
        // Only the assistant knows the screen the points belong to, so it checks the shapes.
        if (tool is "draw" or "clear") actions.Add(new DeskAction(tool, ReadInput(parameters)));

        string? toolUseId = parameters.TryGetProperty("_meta", out JsonElement meta)
            && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("claudecode/toolUseId", out JsonElement use)
            && use.ValueKind == JsonValueKind.String
                ? use.GetString()
                : null;

        Func<DeskCall, CancellationToken, Task<DeskResult>>? onCall = OnCall;
        if (onCall == null) return Ok(id, Result("Nothing was carried out. VoiceDesk is not ready.", [], failed: true));

        string key = id.GetRawText();
        using var off = CancellationTokenSource.CreateLinkedTokenSource(gone);
        _open[key] = off;
        try
        {
            DeskResult result = await onCall(new DeskCall(tool, toolUseId, actions), off.Token);
            return Ok(id, Result(result.Text, result.Pictures, failed: false));
        }
        catch (Exception)
        {
            // What broke stays inside VoiceDesk. The model only needs to know that it cannot rely on this call.
            return Ok(id, Result("VoiceDesk ran into a problem of its own. This call may not have been carried out.", [], failed: true));
        }
        finally
        {
            _open.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, off));
        }
    }

    /// <summary>Reads the group of an act call. Gives the reason when it is not well formed, and then no action counts.</summary>
    private static string? ReadActions(JsonElement parameters, List<DeskAction> actions)
    {
        if (!parameters.TryGetProperty("arguments", out JsonElement arguments)
            || arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty("actions", out JsonElement group)
            || group.ValueKind != JsonValueKind.Array
            || group.GetArrayLength() == 0)
            return "act needs actions: a list with at least one action.";

        if (group.GetArrayLength() > MostActions) return $"A group holds at most {MostActions} actions. Send fewer and look at the screen in between.";

        int number = 0;
        foreach (JsonElement item in group.EnumerateArray())
        {
            number++;
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("action", out JsonElement action)
                || action.ValueKind != JsonValueKind.String
                || !Actions.Contains(action.GetString()!))
                return $"Action {number} has no known name. The names are: {string.Join(", ", Actions)}.";

            var input = new Dictionary<string, JsonElement>();
            foreach (JsonProperty field in item.EnumerateObject())
                if (field.Name != "action") input[field.Name] = field.Value.Clone();
            actions.Add(new DeskAction(action.GetString()!, input));
        }

        return null;
    }

    /// <summary>The input of a call as it came. Empty when there is none that can be read.</summary>
    private static IReadOnlyDictionary<string, JsonElement> ReadInput(JsonElement parameters)
    {
        var input = new Dictionary<string, JsonElement>();
        if (parameters.TryGetProperty("arguments", out JsonElement arguments) && arguments.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty field in arguments.EnumerateObject()) input[field.Name] = field.Value.Clone();
        return input;
    }

    private bool TokenFits(string? authorization)
    {
        string token = _token;
        if (token.Length == 0 || authorization == null) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(authorization), Encoding.UTF8.GetBytes("Bearer " + token));
    }

    private static void Cancel(CancellationTokenSource off)
    {
        try
        {
            off.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The call ended in the same moment.
        }
    }

    private static JsonObject Result(string text, IReadOnlyList<Picture> pictures, bool failed)
    {
        var content = new JsonArray();
        if (text.Length > 0) content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (Picture picture in pictures)
            content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(picture.Bytes), ["mimeType"] = picture.MediaType });
        return new JsonObject { ["content"] = content, ["isError"] = failed };
    }

    private static McpReply Ok(JsonElement id, JsonObject result) =>
        new(200, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()), ["result"] = result }.ToJsonString());

    private static string Error(JsonElement? id, int code, string message) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id is JsonElement given ? JsonNode.Parse(given.GetRawText()) : null,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    }.ToJsonString();

    public async ValueTask DisposeAsync()
    {
        _token = "";
        foreach (CancellationTokenSource off in _open.Values) Cancel(off);
        WebApplication? app = _app;
        _app = null;
        if (app == null) return;
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
