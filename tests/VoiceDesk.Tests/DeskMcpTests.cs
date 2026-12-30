using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

public class DeskMcpTests
{
    private static readonly Picture Screen = new(new byte[] { 9, 8, 7 }, "image/jpeg", 1920, 1080);

    private static McpAsk Post(DeskMcp desk, string body, string? token = null, string? origin = null, string path = "/mcp") =>
        new("POST", path, "Bearer " + (token ?? desk.Token), origin, null, body);

    private static string CallBody(string tool, string arguments, object? id = null, string? toolUse = "toolu_01") =>
        $$"""{"method":"tools/call","params":{"name":"{{tool}}","arguments":{{arguments}},"_meta":{{{(toolUse == null ? "" : $"\"claudecode/toolUseId\":\"{toolUse}\",")}}"progressToken":3} },"jsonrpc":"2.0","id":{{JsonSerializer.Serialize(id ?? 3)}}}""";

    private static DeskMcp Ready(Func<DeskCall, CancellationToken, Task<DeskResult>>? onCall = null)
    {
        var desk = new DeskMcp { OnCall = onCall ?? ((_, _) => Task.FromResult(new DeskResult("1. left_click: OK", [Screen]))) };
        desk.NewToken();
        return desk;
    }

    private static JsonElement Json(McpReply reply)
    {
        using var doc = JsonDocument.Parse(reply.Json!);
        return doc.RootElement.Clone();
    }

    // Who may talk to the server: it hands out the mouse and the keyboard

    [Fact]
    public async Task A_request_without_the_token_is_refused()
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(new McpAsk("POST", "/mcp", null, null, null, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), default);

        Assert.Equal(401, reply.Status);
        Assert.Null(reply.Json);
    }

    [Theory]
    [InlineData("Bearer wrong")]
    [InlineData("Bearer ")]
    [InlineData("")]
    [InlineData("Basic c2FtOnNhbQ==")]
    public async Task A_request_with_a_wrong_token_is_refused(string authorization)
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(new McpAsk("POST", "/mcp", authorization, null, null, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), default);

        Assert.Equal(401, reply.Status);
    }

    [Fact]
    public async Task The_token_alone_without_the_word_bearer_is_refused()
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(new McpAsk("POST", "/mcp", desk.Token, null, null, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), default);

        Assert.Equal(401, reply.Status);
    }

    [Fact]
    public async Task Before_a_token_was_made_nobody_gets_in()
    {
        var desk = new DeskMcp();

        McpReply reply = await desk.HandleAsync(new McpAsk("POST", "/mcp", "Bearer ", null, null, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), default);

        Assert.Equal(401, reply.Status);
    }

    [Fact]
    public async Task Every_start_gets_a_fresh_token_and_the_old_one_stops_working()
    {
        DeskMcp desk = Ready();
        string old = desk.Token;

        string fresh = desk.NewToken();

        Assert.NotEqual(old, fresh);
        Assert.True(fresh.Length >= 32, "too short to be a secret");
        Assert.Equal(401, (await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", token: old), default)).Status);
        Assert.Equal(200, (await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", token: fresh), default)).Status);
    }

    [Theory]
    [InlineData("http://evil.example")]
    [InlineData("http://127.0.0.1:5123")]
    [InlineData("null")]
    [InlineData("")]
    public async Task A_request_from_a_web_page_is_refused_even_with_the_right_token(string origin)
    {
        int calls = 0;
        DeskMcp desk = Ready((_, _) => { calls++; return Task.FromResult(new DeskResult("", [])); });

        McpReply reply = await desk.HandleAsync(Post(desk, CallBody("look", "{}"), origin: origin), default);

        Assert.Equal(403, reply.Status);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/mcp/extra")]
    [InlineData("/other")]
    public async Task Another_path_is_not_found(string path)
    {
        DeskMcp desk = Ready();

        Assert.Equal(404, (await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", path: path), default)).Status);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    [InlineData("PUT")]
    public async Task Only_post_is_taken(string method)
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(new McpAsk(method, "/mcp", "Bearer " + desk.Token, null, null, ""), default);

        Assert.Equal(405, reply.Status);
    }

    // The handshake, as the child does it

    [Fact]
    public async Task Initialize_answers_with_the_version_the_child_asked_for_and_offers_tools()
    {
        DeskMcp desk = Ready();
        string body = """{"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{"roots":{"listChanged":true}},"clientInfo":{"name":"claude-code","version":"2.1.358"}},"jsonrpc":"2.0","id":0}""";

        McpReply reply = await desk.HandleAsync(Post(desk, body), default);

        Assert.Equal(200, reply.Status);
        JsonElement json = Json(reply);
        Assert.Equal("2.0", json.GetProperty("jsonrpc").GetString());
        Assert.Equal(0, json.GetProperty("id").GetInt32());
        JsonElement result = json.GetProperty("result");
        Assert.Equal("2025-11-25", result.GetProperty("protocolVersion").GetString());
        Assert.Equal(JsonValueKind.Object, result.GetProperty("capabilities").GetProperty("tools").ValueKind);
        Assert.Equal("desk", result.GetProperty("serverInfo").GetProperty("name").GetString());
    }

    [Fact]
    public async Task The_probe_the_child_sends_first_is_answered_as_an_unknown_method()
    {
        DeskMcp desk = Ready();
        string body = """{"jsonrpc":"2.0","id":"server-discover-probe-1","method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"} } }""";

        McpReply reply = await desk.HandleAsync(Post(desk, body), default);

        Assert.Equal(200, reply.Status);
        JsonElement json = Json(reply);
        Assert.Equal("server-discover-probe-1", json.GetProperty("id").GetString());
        Assert.Equal(-32601, json.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Theory]
    [InlineData("notifications/initialized")]
    [InlineData("notifications/something_new")]
    public async Task A_notice_gets_no_body(string method)
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(Post(desk, $$"""{"jsonrpc":"2.0","method":"{{method}}"}"""), default);

        Assert.Equal(202, reply.Status);
        Assert.Null(reply.Json);
    }

    [Fact]
    public async Task Ping_is_answered()
    {
        DeskMcp desk = Ready();

        JsonElement json = Json(await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","id":7,"method":"ping"}"""), default));

        Assert.Equal(7, json.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Object, json.GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task The_child_is_offered_act_with_the_17_actions_look_draw_and_clear()
    {
        DeskMcp desk = Ready();

        JsonElement json = Json(await desk.HandleAsync(Post(desk, """{"method":"tools/list","jsonrpc":"2.0","id":1}"""), default));

        JsonElement[] tools = json.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(new[] { "act", "look", "draw", "clear" }, tools.Select(tool => tool.GetProperty("name").GetString()));
        JsonElement item = tools[0].GetProperty("inputSchema").GetProperty("properties").GetProperty("actions").GetProperty("items");
        string?[] names = item.GetProperty("properties").GetProperty("action").GetProperty("enum").EnumerateArray().Select(name => name.GetString()).ToArray();
        Assert.Equal(new[]
        {
            "screenshot", "zoom", "left_click", "right_click", "middle_click", "double_click", "triple_click",
            "left_click_drag", "mouse_move", "left_mouse_down", "left_mouse_up", "cursor_position", "scroll",
            "type", "key", "hold_key", "wait",
        }, names);
        foreach (string field in new[] { "coordinate", "start_coordinate", "region", "text", "scroll_direction", "scroll_amount", "repeat", "duration" })
            Assert.True(item.GetProperty("properties").TryGetProperty(field, out _), field);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    public async Task A_body_that_is_not_json_is_a_parse_error(string body)
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(Post(desk, body), default);

        Assert.Equal(400, reply.Status);
        Assert.Equal(-32700, Json(reply).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Theory]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"ping"}]""")]
    [InlineData("""{"jsonrpc":"2.0","id":1}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":5}""")]
    [InlineData("7")]
    public async Task A_body_that_is_no_request_is_refused(string body)
    {
        DeskMcp desk = Ready();

        McpReply reply = await desk.HandleAsync(Post(desk, body), default);

        Assert.Equal(400, reply.Status);
        Assert.Equal(-32600, Json(reply).GetProperty("error").GetProperty("code").GetInt32());
    }

    // The two tools

    [Fact]
    public async Task Look_reaches_the_brain_and_its_picture_goes_back_as_an_image()
    {
        DeskCall? got = null;
        DeskMcp desk = Ready((call, _) =>
        {
            got = call;
            return Task.FromResult(new DeskResult("The screen right now.", [Screen]));
        });

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("look", "{}", id: 2, toolUse: "toolu_01T1")), default));

        Assert.Equal("look", got!.Tool);
        Assert.Equal("toolu_01T1", got.ToolUseId);
        Assert.Empty(got.Actions);
        Assert.Equal(2, json.GetProperty("id").GetInt32());
        JsonElement result = json.GetProperty("result");
        Assert.False(result.GetProperty("isError").GetBoolean());
        JsonElement[] content = result.GetProperty("content").EnumerateArray().ToArray();
        Assert.Equal(2, content.Length);
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("The screen right now.", content[0].GetProperty("text").GetString());
        Assert.Equal("image", content[1].GetProperty("type").GetString());
        Assert.Equal("image/jpeg", content[1].GetProperty("mimeType").GetString());
        Assert.Equal(Convert.ToBase64String(Screen.Bytes), content[1].GetProperty("data").GetString());
    }

    [Fact]
    public async Task Act_reaches_the_brain_as_a_group_of_actions_with_their_inputs()
    {
        DeskCall? got = null;
        DeskMcp desk = Ready((call, _) =>
        {
            got = call;
            return Task.FromResult(new DeskResult("1. left_click: OK\n2. type: OK", []));
        });
        string arguments = """{"actions":[{"action":"left_click","coordinate":[1500,800]},{"action":"type","text":"hello"}]}""";

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("act", arguments, id: "call-9")), default));

        Assert.Equal("act", got!.Tool);
        Assert.Equal(new[] { "left_click", "type" }, got.Actions.Select(action => action.Name));
        Assert.Equal(1500, got.Actions[0].Input["coordinate"][0].GetInt32());
        Assert.Equal(800, got.Actions[0].Input["coordinate"][1].GetInt32());
        Assert.False(got.Actions[0].Input.ContainsKey("action"));
        Assert.Equal("hello", got.Actions[1].Input["text"].GetString());
        Assert.Equal("call-9", json.GetProperty("id").GetString());
        Assert.Equal("1. left_click: OK\n2. type: OK", Assert.Single(json.GetProperty("result").GetProperty("content").EnumerateArray()).GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_call_without_the_id_of_the_child_still_works()
    {
        DeskCall? got = null;
        DeskMcp desk = Ready((call, _) =>
        {
            got = call;
            return Task.FromResult(new DeskResult("ok", []));
        });

        await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"look"}}"""), default);

        Assert.Null(got!.ToolUseId);
    }

    [Fact]
    public async Task A_call_stays_open_until_the_brain_answers_it()
    {
        var answer = new TaskCompletionSource<DeskResult>();
        DeskMcp desk = Ready((_, _) => answer.Task);

        Task<McpReply> held = desk.HandleAsync(Post(desk, CallBody("act", """{"actions":[{"action":"wait","duration":1}]}""")), default);
        await Task.Delay(50);
        Assert.False(held.IsCompleted);

        answer.SetResult(new DeskResult("1. wait: OK", [Screen]));
        McpReply reply = await held.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(200, reply.Status);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"actions":[]}""")]
    [InlineData("""{"actions":"left_click"}""")]
    [InlineData("""{"actions":["left_click"]}""")]
    [InlineData("""{"actions":[{"coordinate":[1,2]}]}""")]
    [InlineData("""{"actions":[{"action":7}]}""")]
    [InlineData("""{"actions":[{"action":"left_click","coordinate":[1,2]},{"action":"format_disk"}]}""")]
    [InlineData("""{"actions":[{"action":"LEFT_CLICK"}]}""")]
    public async Task A_group_that_is_not_well_formed_is_sent_back_without_touching_anything(string arguments)
    {
        int calls = 0;
        DeskMcp desk = Ready((_, _) => { calls++; return Task.FromResult(new DeskResult("", [])); });

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("act", arguments)), default));

        Assert.Equal(0, calls);
        JsonElement result = json.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains("Nothing was carried out", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_group_of_more_actions_than_anyone_plans_at_once_is_sent_back()
    {
        int calls = 0;
        DeskMcp desk = Ready((_, _) => { calls++; return Task.FromResult(new DeskResult("", [])); });
        string many = string.Join(",", Enumerable.Repeat("""{"action":"wait","duration":0}""", DeskMcp.MostActions + 1));

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("act", $$"""{"actions":[{{many}}]}""")), default));

        Assert.Equal(0, calls);
        Assert.True(json.GetProperty("result").GetProperty("isError").GetBoolean());
    }

    [Fact]
    public async Task A_tool_that_does_not_exist_is_an_error()
    {
        DeskMcp desk = Ready();

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("bash", """{"command":"dir"}""")), default));

        Assert.Equal(-32602, json.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task A_brain_that_breaks_gives_a_plain_error_without_its_inner_words()
    {
        DeskMcp desk = Ready((_, _) => throw new InvalidOperationException(@"secret path C:\People\Sam\notes.txt"));

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("look", "{}")), default));

        JsonElement result = json.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.DoesNotContain("secret path", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Without_a_brain_behind_it_a_call_is_an_error_and_does_not_hang()
    {
        var desk = new DeskMcp();
        desk.NewToken();

        JsonElement json = Json(await desk.HandleAsync(Post(desk, CallBody("look", "{}")), default).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.True(json.GetProperty("result").GetProperty("isError").GetBoolean());
    }

    // The child gives a call up

    [Fact]
    public async Task A_cancel_notice_of_the_child_tells_the_brain_which_call_is_off()
    {
        var gaveUp = new TaskCompletionSource();
        var answer = new TaskCompletionSource<DeskResult>();
        DeskMcp desk = Ready((_, off) =>
        {
            off.Register(() => gaveUp.TrySetResult());
            return answer.Task;
        });
        Task<McpReply> held = desk.HandleAsync(Post(desk, CallBody("act", """{"actions":[{"action":"wait"}]}""", id: 5)), default);

        McpReply notice = await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":5,"reason":"AbortError: remote-cancel"}}"""), default);

        Assert.Equal(202, notice.Status);
        await gaveUp.Task.WaitAsync(TimeSpan.FromSeconds(5));
        answer.SetResult(new DeskResult(Texts.StoppedByPerson, []));
        Assert.Equal(200, (await held.WaitAsync(TimeSpan.FromSeconds(5))).Status);
    }

    [Fact]
    public async Task A_cancel_notice_for_another_call_changes_nothing()
    {
        bool off = false;
        var answer = new TaskCompletionSource<DeskResult>();
        DeskMcp desk = Ready((_, token) =>
        {
            token.Register(() => off = true);
            return answer.Task;
        });
        Task<McpReply> held = desk.HandleAsync(Post(desk, CallBody("look", "{}", id: 5)), default);

        await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":6}}"""), default);
        await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"5"}}"""), default);
        await desk.HandleAsync(Post(desk, """{"jsonrpc":"2.0","method":"notifications/cancelled"}"""), default);

        Assert.False(off);
        answer.SetResult(new DeskResult("ok", []));
        await held.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_child_that_hangs_up_tells_the_brain_too()
    {
        var gaveUp = new TaskCompletionSource();
        using var gone = new CancellationTokenSource();
        DeskMcp desk = Ready((_, off) =>
        {
            off.Register(() => gaveUp.TrySetResult());
            return new TaskCompletionSource<DeskResult>().Task;
        });

        _ = desk.HandleAsync(Post(desk, CallBody("look", "{}")), gone.Token);
        gone.Cancel();

        await gaveUp.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // Over a real local connection

    [Fact]
    public async Task It_listens_on_this_pc_only_and_serves_the_child_over_http()
    {
        await using DeskMcp desk = Ready();
        await desk.StartAsync();
        using var http = new HttpClient();

        Assert.StartsWith("http://127.0.0.1:", desk.Url);
        Assert.EndsWith("/mcp", desk.Url);
        Assert.InRange(desk.Port, 1, 65535);

        using HttpResponseMessage reply = await http.SendAsync(Request(desk, CallBody("act", """{"actions":[{"action":"left_click","coordinate":[10,20]}]}""")));

        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal("application/json", reply.Content.Headers.ContentType!.MediaType);
        using var doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        Assert.Equal("1. left_click: OK", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Over_http_the_token_the_origin_and_the_host_are_checked()
    {
        await using DeskMcp desk = Ready();
        await desk.StartAsync();
        using var http = new HttpClient();
        string ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";

        using var noToken = Request(desk, ping);
        noToken.Headers.Authorization = null;
        using var fromPage = Request(desk, ping);
        fromPage.Headers.Add("Origin", "http://evil.example");
        using var otherHost = Request(desk, ping);
        otherHost.Headers.Host = "evil.example:" + desk.Port;
        using var get = new HttpRequestMessage(HttpMethod.Get, desk.Url);
        get.Headers.TryAddWithoutValidation("Authorization", "Bearer " + desk.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(noToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(fromPage)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(otherHost)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.SendAsync(get)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Request(desk, ping))).StatusCode);
    }

    private static HttpRequestMessage Request(DeskMcp desk, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, desk.Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + desk.Token);
        return request;
    }

    // Drawing on the screen

    [Fact]
    public async Task The_draw_tool_is_offered_with_the_words_and_the_form_of_the_shapes()
    {
        DeskMcp desk = Ready();

        JsonElement json = Json(await desk.HandleAsync(Post(desk, """{"method":"tools/list","jsonrpc":"2.0","id":1}"""), default));

        JsonElement draw = json.GetProperty("result").GetProperty("tools").EnumerateArray().Single(tool => tool.GetProperty("name").GetString() == "draw");
        Assert.Equal(Shapes.ToolDescription, draw.GetProperty("description").GetString());
        using var form = JsonDocument.Parse(Shapes.ToolInputSchema);
        Assert.True(JsonElement.DeepEquals(form.RootElement, draw.GetProperty("inputSchema")));
    }

    [Fact]
    public async Task A_draw_call_is_passed_on_with_its_shapes_as_they_came()
    {
        DeskCall? got = null;
        DeskMcp desk = Ready((call, _) => { got = call; return Task.FromResult(new DeskResult("Drawn.", [])); });

        McpReply reply = await desk.HandleAsync(Post(desk, CallBody("draw", """{"shapes":[{"kind":"box","region":[1,2,30,40]}]}""")), default);

        Assert.Equal(("draw", "toolu_01"), (got!.Tool, got.ToolUseId));
        DeskAction action = Assert.Single(got.Actions);
        Assert.Equal("draw", action.Name);
        Assert.Equal("""[{"kind":"box","region":[1,2,30,40]}]""", action.Input["shapes"].GetRawText());
        JsonElement result = Json(reply).GetProperty("result");
        Assert.False(result.GetProperty("isError").GetBoolean());
        Assert.Equal("Drawn.", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("draw", "{}")]
    [InlineData("draw", "null")]
    [InlineData("draw", "[1]")]
    [InlineData("clear", "{}")]
    [InlineData("clear", "null")]
    public async Task A_draw_or_clear_call_without_usable_input_is_passed_on_with_none(string tool, string arguments)
    {
        DeskCall? got = null;
        DeskMcp desk = Ready((call, _) => { got = call; return Task.FromResult(new DeskResult("", [])); });

        await desk.HandleAsync(Post(desk, CallBody(tool, arguments)), default);

        DeskAction action = Assert.Single(got!.Actions);
        Assert.Equal(tool, action.Name);
        Assert.Empty(action.Input);
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("clear")]
    public async Task Draw_and_clear_are_tools_of_their_own_and_no_actions_of_a_group(string name)
    {
        int calls = 0;
        DeskMcp desk = Ready((_, _) => { calls++; return Task.FromResult(new DeskResult("", [])); });

        McpReply reply = await desk.HandleAsync(Post(desk, CallBody("act", $$"""{"actions":[{"action":"{{name}}"}]}""")), default);

        Assert.True(Json(reply).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal(0, calls);
    }
}
