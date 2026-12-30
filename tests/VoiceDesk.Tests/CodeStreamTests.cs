using System.Text.Json;
using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

public class CodeStreamTests
{
    // Reading the lines of the child

    [Fact]
    public void The_answer_to_hello_tells_a_sign_in_on_the_plan()
    {
        var answer = Assert.IsType<CodeLine.Answer>(CodeStream.Read(Lines.Hello("hello_1", Lines.PlanAccount)));

        Assert.Equal("hello_1", answer.RequestId);
        Assert.True(answer.Ok);
        Assert.Equal(CodeSignIn.Plan, answer.Account!.SignIn);
    }

    [Fact]
    public void The_answer_to_hello_tells_that_nobody_signed_in()
    {
        var answer = Assert.IsType<CodeLine.Answer>(CodeStream.Read(Lines.Hello("hello_1", Lines.NoAccount)));

        Assert.Equal(CodeSignIn.None, answer.Account!.SignIn);
    }

    [Theory]
    [InlineData("""{"apiKeySource":"ANTHROPIC_API_KEY","tokenSource":"none","apiProvider":"firstParty"}""")]
    [InlineData("""{"apiKeySource":"user","subscriptionType":"Claude Max","apiProvider":"firstParty"}""")]
    [InlineData("""{"email":"sam@example.com","subscriptionType":"Claude Max","apiProvider":"firstParty","apiKeySource":"apiKeyHelper"}""")]
    public void An_account_that_names_a_key_counts_as_a_key_whatever_else_it_says(string account)
    {
        var answer = Assert.IsType<CodeLine.Answer>(CodeStream.Read(Lines.Hello("hello_1", account)));

        Assert.Equal(CodeSignIn.Key, answer.Account!.SignIn);
    }

    [Theory]
    [InlineData("""{"subscriptionType":"Claude Max","apiProvider":"bedrock"}""")]
    [InlineData("""{"subscriptionType":"","apiProvider":"firstParty"}""")]
    [InlineData("""{"email":"sam@example.com","apiProvider":"firstParty"}""")]
    [InlineData("""{}""")]
    public void Only_a_plan_at_the_maker_itself_counts_as_signed_in(string account)
    {
        var answer = Assert.IsType<CodeLine.Answer>(CodeStream.Read(Lines.Hello("hello_1", account)));

        Assert.Equal(CodeSignIn.None, answer.Account!.SignIn);
    }

    [Fact]
    public void The_answer_to_an_interrupt_has_no_account()
    {
        var answer = Assert.IsType<CodeLine.Answer>(CodeStream.Read(Lines.Interrupted("stop_3")));

        Assert.Equal("stop_3", answer.RequestId);
        Assert.True(answer.Ok);
        Assert.Null(answer.Account);
    }

    [Fact]
    public void The_init_line_tells_where_the_key_comes_from()
    {
        Assert.Equal("none", Assert.IsType<CodeLine.Init>(CodeStream.Read(Lines.Init())).ApiKeySource);
        Assert.Equal("ANTHROPIC_API_KEY", Assert.IsType<CodeLine.Init>(CodeStream.Read(Lines.Init("ANTHROPIC_API_KEY"))).ApiKeySource);
    }

    [Fact]
    public void The_init_line_tells_which_tools_the_model_got()
    {
        Assert.Equal(new[] { "mcp__desk__act", "mcp__desk__look" }, Assert.IsType<CodeLine.Init>(CodeStream.Read(Lines.Init())).Tools);
        Assert.Empty(Assert.IsType<CodeLine.Init>(CodeStream.Read(Lines.Init(tools: "[]"))).Tools);
        Assert.Empty(Assert.IsType<CodeLine.Init>(CodeStream.Read("""{"type":"system","subtype":"init","tools":"none"}""")).Tools);
    }

    [Fact]
    public void An_init_line_that_does_not_say_is_not_read_as_none()
    {
        var init = Assert.IsType<CodeLine.Init>(CodeStream.Read("""{"type":"system","subtype":"init","model":"claude-sonnet-5-6"}"""));

        Assert.NotEqual("none", init.ApiKeySource);
    }

    [Fact]
    public void Words_of_the_model_come_with_their_message_and_its_cost()
    {
        var said = Assert.IsType<CodeLine.Assistant>(CodeStream.Read(Lines.Text("Opening the editor.", "msg_7", input: 2, output: 25, read: 17537, write: 2754)));

        Assert.Equal("msg_7", said.MessageId);
        Assert.Equal("Opening the editor.", said.Text);
        Assert.Empty(said.ToolUses);
        Assert.Equal(new BrainUse(2, 25, 17537, 2754, 0), said.Use);
    }

    [Fact]
    public void A_tool_call_of_the_model_comes_with_its_id()
    {
        var called = Assert.IsType<CodeLine.Assistant>(CodeStream.Read(Lines.ToolUse("toolu_01G3", "act", """{"actions":[{"action":"left_click","coordinate":[1500,800]}]}""")));

        Assert.Equal(new[] { "toolu_01G3" }, called.ToolUses);
        Assert.Equal("", called.Text);
    }

    [Fact]
    public void Thinking_is_not_text_for_the_person()
    {
        var thought = Assert.IsType<CodeLine.Assistant>(CodeStream.Read(Lines.Thinking("msg_2")));

        Assert.Equal("", thought.Text);
        Assert.Equal("msg_2", thought.MessageId);
    }

    [Fact]
    public void The_result_line_ends_the_turn_with_the_final_words_and_the_whole_cost()
    {
        var result = Assert.IsType<CodeLine.Result>(CodeStream.Read(Lines.Done("done")));

        Assert.False(result.IsError);
        Assert.Equal("success", result.Subtype);
        Assert.Equal("done", result.Text);
        Assert.Equal("end_turn", result.StopReason);
        Assert.Null(result.ApiError);
        Assert.Equal(new BrainUse(10, 312, 86915, 28746, 0), result.Use);
    }

    [Fact]
    public void An_interrupted_turn_ends_with_an_error_and_no_words()
    {
        var result = Assert.IsType<CodeLine.Result>(CodeStream.Read(Lines.Aborted()));

        Assert.True(result.IsError);
        Assert.Equal("error_during_execution", result.Subtype);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public void A_profile_nobody_signed_in_to_says_so_in_the_result()
    {
        var result = Assert.IsType<CodeLine.Result>(CodeStream.Read(Lines.NotSignedIn()));

        Assert.True(result.IsError);
        Assert.Equal("no_credential", result.ApiError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("{ broken")]
    [InlineData("[1,2,3]")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("""{"no":"type"}""")]
    [InlineData("""{"type":7}""")]
    [InlineData("""{"type":"assistant"}""")]
    [InlineData("""{"type":"assistant","message":{"content":"plain"}}""")]
    [InlineData("""{"type":"result","usage":"none","result":5}""")]
    [InlineData("""{"type":"control_response"}""")]
    [InlineData("""{"type":"something_new","data":{"deep":[1,{"er":null}]}}""")]
    public void A_line_that_is_broken_or_unknown_never_throws(string line)
    {
        CodeLine read = CodeStream.Read(line);

        Assert.NotNull(read);
    }

    [Theory]
    [InlineData(Lines.HookStarted)]
    [InlineData(Lines.RateLimit)]
    public void Lines_that_do_not_matter_are_passed_over(string line)
    {
        Assert.IsType<CodeLine.Other>(CodeStream.Read(line));
    }

    [Fact]
    public void The_echo_of_a_tool_result_is_passed_over()
    {
        Assert.IsType<CodeLine.Other>(CodeStream.Read(Lines.Echo("toolu_01G3")));
    }

    // Writing to the child

    [Fact]
    public void Words_are_written_as_one_user_message_on_one_line()
    {
        string line = CodeStream.Words("open the editor\nand write \"hello\"", null);

        Assert.DoesNotContain('\n', line);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("user", doc.RootElement.GetProperty("type").GetString());
        JsonElement message = doc.RootElement.GetProperty("message");
        Assert.Equal("user", message.GetProperty("role").GetString());
        JsonElement only = Assert.Single(message.GetProperty("content").EnumerateArray());
        Assert.Equal("text", only.GetProperty("type").GetString());
        Assert.Equal("open the editor\nand write \"hello\"", only.GetProperty("text").GetString());
    }

    [Fact]
    public void A_picture_goes_in_front_of_the_words()
    {
        var screen = new Picture(new byte[] { 1, 2, 3, 250 }, "image/jpeg", 1920, 1080);

        using var doc = JsonDocument.Parse(CodeStream.Words("what is this?", screen));

        JsonElement[] content = doc.RootElement.GetProperty("message").GetProperty("content").EnumerateArray().ToArray();
        Assert.Equal(2, content.Length);
        Assert.Equal("image", content[0].GetProperty("type").GetString());
        JsonElement source = content[0].GetProperty("source");
        Assert.Equal("base64", source.GetProperty("type").GetString());
        Assert.Equal("image/jpeg", source.GetProperty("media_type").GetString());
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3, 250 }), source.GetProperty("data").GetString());
        Assert.Equal("what is this?", content[1].GetProperty("text").GetString());
    }

    [Fact]
    public void Words_in_russian_and_odd_characters_survive()
    {
        string words = "открой блокнот \u0000 <b>&amp;</b> '; DROP TABLE notes; -- \ud83d\ude00";

        using var doc = JsonDocument.Parse(CodeStream.Words(words, null));

        Assert.Equal(words, doc.RootElement.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public void Hello_and_interrupt_are_written_as_the_child_expects_them()
    {
        Assert.Equal("""{"type":"control_request","request_id":"hello_1","request":{"subtype":"initialize"}}""", CodeStream.Hello("hello_1"));
        Assert.Equal("""{"type":"control_request","request_id":"stop_2","request":{"subtype":"interrupt"}}""", CodeStream.Interrupt("stop_2"));
    }
}
