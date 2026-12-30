using System.Text.Json;
using System.Text.Json.Nodes;
using VoiceDesk.Core;

namespace VoiceDesk.Claude;

/// <summary>How the child pays for its requests.</summary>
internal enum CodeSignIn
{
    /// <summary>Signed in to a plan at the maker itself. The only way VoiceDesk works.</summary>
    Plan,

    /// <summary>Nobody signed in to the profile folder.</summary>
    None,

    /// <summary>A key would be billed. VoiceDesk never sends a prompt then.</summary>
    Key,
}

/// <summary>The account as the child reports it before any prompt.</summary>
internal sealed record CodeAccount(string Plan, string ApiKeySource, string Provider)
{
    public CodeSignIn SignIn =>
        ApiKeySource.Length > 0 && !ApiKeySource.Equals("none", StringComparison.OrdinalIgnoreCase) ? CodeSignIn.Key
        : Plan.Length > 0 && Provider == "firstParty" ? CodeSignIn.Plan
        : CodeSignIn.None;
}

/// <summary>One line of the child, as far as the brain cares about it.</summary>
internal abstract record CodeLine
{
    /// <summary>The answer to a request of ours: hello or interrupt. Only the answer to hello has an account.</summary>
    public sealed record Answer(string RequestId, bool Ok, CodeAccount? Account) : CodeLine;

    /// <summary>The start of a turn. It comes after the words were written, never before.</summary>
    public sealed record Init(string ApiKeySource, IReadOnlyList<string> Tools) : CodeLine;

    /// <summary>A piece of the model's turn: words for the person, a tool call, or thinking (neither).</summary>
    public sealed record Assistant(string MessageId, string Text, IReadOnlyList<string> ToolUses, BrainUse Use) : CodeLine;

    /// <summary>The end of a turn.</summary>
    public sealed record Result(bool IsError, string Subtype, string Text, string StopReason, string? ApiError, BrainUse Use) : CodeLine;

    /// <summary>Anything else: hooks, limits, echoes, lines of a newer version.</summary>
    public sealed record Other : CodeLine;
}

/// <summary>Reads the lines the child writes and writes the lines it reads. One JSON object per line.</summary>
internal static class CodeStream
{
    private static readonly CodeLine Unknown = new CodeLine.Other();

    /// <summary>Never throws: a line that is broken or new is passed over.</summary>
    public static CodeLine Read(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return Unknown;

        // The echo of a tool result carries a whole picture. Nothing in it is needed, so it is not even parsed.
        if (line.StartsWith("{\"type\":\"user\"", StringComparison.Ordinal)) return Unknown;
        try
        {
            using var doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Unknown;

            return Text(root, "type") switch
            {
                "control_response" => ReadAnswer(root),
                "system" when Text(root, "subtype") == "init" => new CodeLine.Init(Text(root, "apiKeySource"), Strings(root, "tools")),
                "assistant" => ReadAssistant(root),
                "result" => new CodeLine.Result(
                    root.TryGetProperty("is_error", out JsonElement error) && error.ValueKind == JsonValueKind.True,
                    Text(root, "subtype"),
                    Text(root, "result"),
                    Text(root, "stop_reason"),
                    Text(root, "api_error") is { Length: > 0 } apiError ? apiError : null,
                    Use(root)),
                _ => Unknown,
            };
        }
        catch (JsonException)
        {
            return Unknown;
        }
    }

    private static CodeLine ReadAnswer(JsonElement root)
    {
        if (!Object(root, "response", out JsonElement response)) return Unknown;

        CodeAccount? account = null;
        if (Object(response, "response", out JsonElement body) && Object(body, "account", out JsonElement given))
            account = new CodeAccount(Text(given, "subscriptionType"), Text(given, "apiKeySource"), Text(given, "apiProvider"));

        return new CodeLine.Answer(Text(response, "request_id"), Text(response, "subtype") == "success", account);
    }

    private static CodeLine ReadAssistant(JsonElement root)
    {
        if (!Object(root, "message", out JsonElement message)) return Unknown;

        var text = new List<string>();
        var toolUses = new List<string>();
        if (message.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object) continue;
                string kind = Text(block, "type");
                if (kind == "text" && Text(block, "text") is { Length: > 0 } words) text.Add(words);
                if (kind == "tool_use") toolUses.Add(Text(block, "id"));
            }
        }

        return new CodeLine.Assistant(Text(message, "id"), string.Join("\n", text), toolUses, Use(message));
    }

    private static BrainUse Use(JsonElement holder)
    {
        if (!Object(holder, "usage", out JsonElement usage)) return BrainUse.None;
        return new BrainUse(
            Number(usage, "input_tokens"),
            Number(usage, "output_tokens"),
            Number(usage, "cache_read_input_tokens"),
            Number(usage, "cache_creation_input_tokens"),
            0);
    }

    private static bool Object(JsonElement holder, string name, out JsonElement value) =>
        holder.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    private static string Text(JsonElement holder, string name) =>
        holder.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static IReadOnlyList<string> Strings(JsonElement holder, string name) =>
        holder.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
            : [];

    private static long Number(JsonElement holder, string name) =>
        holder.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : 0;

    /// <summary>The person's words as one user message, with the screen picture in front of them when there is one.</summary>
    public static string Words(string text, Picture? screen)
    {
        var content = new JsonArray();
        if (screen != null) content.Add(PictureBlock(screen));
        content.Add(new JsonObject { ["type"] = "text", ["text"] = text });

        return new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
        }.ToJsonString();
    }

    private static JsonObject PictureBlock(Picture picture) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject
        {
            ["type"] = "base64",
            ["media_type"] = picture.MediaType,
            ["data"] = Convert.ToBase64String(picture.Bytes),
        },
    };

    /// <summary>Asks the child who it is signed in as. It answers without a request to the model.</summary>
    public static string Hello(string id) => Request(id, "initialize");

    /// <summary>Ends the running turn. The child stays and keeps the conversation.</summary>
    public static string Interrupt(string id) => Request(id, "interrupt");

    private static string Request(string id, string subtype) => new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = id,
        ["request"] = new JsonObject { ["subtype"] = subtype },
    }.ToJsonString();
}
