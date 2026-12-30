using System.Text.Json;
using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

public class CodeStartTests
{
    private const string Home = @"C:\People\Sam\AppData\Roaming\VoiceDesk";
    private const string Profile = Home + @"\claude";
    private const string ProfileSettings = Profile + @"\settings.json";
    private const string Exe = @"C:\Tools\claude.exe";

    private static CodeOptions Options() => new() { Exe = Exe, Model = "sonnet", Effort = "low" };

    private static CodePlan Prepare(FakeHost host, CodeOptions? options = null) =>
        CodeStart.Prepare(host, options ?? Options(), "http://127.0.0.1:5123/mcp", "token-of-this-start");

    // The environment of the child

    [Theory]
    [InlineData("ANTHROPIC_API_KEY")]
    [InlineData("ANTHROPIC_AUTH_TOKEN")]
    [InlineData("ANTHROPIC_BASE_URL")]
    [InlineData("anthropic_api_key")]
    [InlineData("CLAUDE_CODE_OAUTH_TOKEN")]
    [InlineData("CLAUDE_CODE_USE_BEDROCK")]
    [InlineData("CLAUDECODE")]
    [InlineData("Claude_Effort")]
    public void A_variable_of_another_claude_never_reaches_the_child(string name)
    {
        var host = new FakeHost();
        host.Variables[name] = "made-up";

        CodePlan plan = Prepare(host);

        Assert.DoesNotContain(plan.Environment.Keys, key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("made-up", plan.Environment.Values);
    }

    [Fact]
    public void The_child_gets_a_profile_folder_of_its_own_whatever_was_set_before()
    {
        var host = new FakeHost();
        host.Variables["CLAUDE_CONFIG_DIR"] = @"C:\People\Sam\.claude";

        CodePlan plan = Prepare(host);

        Assert.Equal(Profile, plan.Environment["CLAUDE_CONFIG_DIR"]);
        Assert.Single(plan.Environment.Keys, key => string.Equals(key, "CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_path_of_git_bash_and_the_plain_variables_are_kept()
    {
        var host = new FakeHost();
        host.Variables["CLAUDE_CODE_GIT_BASH_PATH"] = @"C:\Git\bin\bash.exe";

        CodePlan plan = Prepare(host);

        Assert.Equal(@"C:\Git\bin\bash.exe", plan.Environment["CLAUDE_CODE_GIT_BASH_PATH"]);
        Assert.Equal(@"C:\Windows", plan.Environment["SystemRoot"]);
        Assert.Equal(@"C:\Windows\System32", plan.Environment["PATH"]);
    }

    [Fact]
    public void A_held_call_may_wait_a_whole_day()
    {
        CodePlan plan = Prepare(new FakeHost());

        Assert.Equal("86400000", plan.Environment["MCP_TOOL_TIMEOUT"]);
        Assert.True(int.Parse(plan.Environment["MCP_TIMEOUT"]) >= 10000);
    }

    [Fact]
    public void The_child_does_not_update_the_program_behind_the_person_s_back()
    {
        CodePlan plan = Prepare(new FakeHost());

        Assert.Equal("1", plan.Environment["DISABLE_AUTOUPDATER"]);
    }

    // The command line

    [Fact]
    public void The_child_is_started_with_the_settled_command_line()
    {
        CodePlan plan = Prepare(new FakeHost());

        Assert.Equal(Exe, plan.Exe);
        Assert.Equal(Home + @"\work", plan.WorkFolder);
        Assert.Equal(new[]
        {
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--verbose",
            "--mcp-config", Home + @"\code\mcp.json",
            "--strict-mcp-config",
            "--tools", "",
            "--allowedTools", "mcp__desk__*",
            "--permission-mode", "dontAsk",
            "--permission-prompts", "none",
            "--system-prompt-file", Home + @"\code\prompt.txt",
            "--disable-slash-commands",
            "--no-session-persistence",
            "--settings", Home + @"\code\settings.json",
            "--model", "sonnet",
            "--effort", "low",
        }, plan.Arguments);
    }

    [Theory]
    [InlineData("--bare")]
    [InlineData("--safe-mode")]
    [InlineData("--restricted")]
    [InlineData("--setting-sources")]
    [InlineData("--dangerously-skip-permissions")]
    public void The_command_line_never_holds_a_flag_that_drops_the_sign_in_or_the_settings(string flag)
    {
        Assert.DoesNotContain(flag, Prepare(new FakeHost()).Arguments);
    }

    [Fact]
    public void Model_and_effort_come_from_the_options()
    {
        CodePlan plan = Prepare(new FakeHost(), new CodeOptions { Exe = Exe, Model = "haiku", Effort = "medium" });

        var args = plan.Arguments.ToList();
        Assert.Equal("haiku", args[args.IndexOf("--model") + 1]);
        Assert.Equal("medium", args[args.IndexOf("--effort") + 1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sonnet --bare")]
    [InlineData("-x")]
    public void A_model_name_that_could_add_a_flag_is_refused(string model)
    {
        var problem = Assert.Throws<CodeProblem>(() => Prepare(new FakeHost(), new CodeOptions { Exe = Exe, Model = model }));
        Assert.Contains("model", problem.Message);
    }

    [Fact]
    public void An_unknown_effort_is_refused()
    {
        var problem = Assert.Throws<CodeProblem>(() => Prepare(new FakeHost(), new CodeOptions { Exe = Exe, Effort = "huge" }));
        Assert.Contains("effort", problem.Message);
    }

    // The files of one start

    [Fact]
    public void The_server_file_names_the_local_address_and_the_token_of_this_start()
    {
        var host = new FakeHost();
        Prepare(host);

        using var doc = JsonDocument.Parse(host.Files[Home + @"\code\mcp.json"]);
        JsonElement desk = doc.RootElement.GetProperty("mcpServers").GetProperty("desk");
        Assert.Equal("http", desk.GetProperty("type").GetString());
        Assert.Equal("http://127.0.0.1:5123/mcp", desk.GetProperty("url").GetString());
        Assert.Equal("Bearer token-of-this-start", desk.GetProperty("headers").GetProperty("Authorization").GetString());
    }

    [Fact]
    public void The_settings_given_on_the_command_line_keep_the_history_too()
    {
        var host = new FakeHost();
        Prepare(host);

        using var doc = JsonDocument.Parse(host.Files[Home + @"\code\settings.json"]);
        Assert.Equal(100000, doc.RootElement.GetProperty("cleanupPeriodDays").GetInt32());
    }

    [Fact]
    public void The_instructions_are_written_to_the_prompt_file()
    {
        var host = new FakeHost();
        Prepare(host);

        Assert.Equal(CodePrompt.Text, host.Files[Home + @"\code\prompt.txt"]);
    }

    [Fact]
    public void The_folders_are_made_before_the_child_starts()
    {
        var host = new FakeHost();
        Prepare(host);

        Assert.Contains(Profile, host.Folders);
        Assert.Contains(Home + @"\work", host.Folders);
        Assert.Contains(Home + @"\code", host.Folders);
    }

    [Fact]
    public void Without_a_home_folder_nothing_is_started()
    {
        var host = new FakeHost();
        host.Variables.Remove("APPDATA");

        Assert.Throws<CodeProblem>(() => Prepare(host));
        Assert.Empty(host.Writes);
    }

    // The settings of the profile folder: the history is never cleaned up

    [Fact]
    public void A_profile_without_settings_gets_them_before_the_first_start()
    {
        var host = new FakeHost();
        Prepare(host);

        using var doc = JsonDocument.Parse(host.Files[ProfileSettings]);
        Assert.Equal(100000, doc.RootElement.GetProperty("cleanupPeriodDays").GetInt32());
    }

    [Fact]
    public void A_missing_number_of_days_is_added_and_the_other_keys_stay()
    {
        var host = new FakeHost();
        host.Files[ProfileSettings] = """{"theme":"dark","env":{"LANG":"ru"}}""";

        Prepare(host);

        using var doc = JsonDocument.Parse(host.Files[ProfileSettings]);
        Assert.Equal(100000, doc.RootElement.GetProperty("cleanupPeriodDays").GetInt32());
        Assert.Equal("dark", doc.RootElement.GetProperty("theme").GetString());
        Assert.Equal("ru", doc.RootElement.GetProperty("env").GetProperty("LANG").GetString());
    }

    [Theory]
    [InlineData("30")]
    [InlineData("0")]
    [InlineData("99999")]
    [InlineData("-1")]
    [InlineData("\"forever\"")]
    [InlineData("null")]
    public void A_number_of_days_that_is_too_low_is_raised(string days)
    {
        var host = new FakeHost();
        host.Files[ProfileSettings] = $$"""{"cleanupPeriodDays":{{days}},"theme":"dark"}""";

        Prepare(host);

        using var doc = JsonDocument.Parse(host.Files[ProfileSettings]);
        Assert.Equal(100000, doc.RootElement.GetProperty("cleanupPeriodDays").GetInt32());
        Assert.Equal("dark", doc.RootElement.GetProperty("theme").GetString());
    }

    [Fact]
    public void A_higher_number_of_days_is_never_lowered_and_the_file_is_left_alone()
    {
        var host = new FakeHost();
        string before = """{ "cleanupPeriodDays": 250000, "theme": "dark" }""";
        host.Files[ProfileSettings] = before;

        Prepare(host);

        Assert.Equal(before, host.Files[ProfileSettings]);
        Assert.DoesNotContain(ProfileSettings, host.Writes);
    }

    [Fact]
    public void Settings_that_already_hold_the_number_are_not_written_again()
    {
        var host = new FakeHost();
        host.Files[ProfileSettings] = """{"cleanupPeriodDays":100000}""";

        Prepare(host);

        Assert.DoesNotContain(ProfileSettings, host.Writes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ this is not json")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    public void Settings_that_cannot_be_read_are_left_alone_and_nothing_is_started(string text)
    {
        var host = new FakeHost();
        host.Files[ProfileSettings] = text;

        var problem = Assert.Throws<CodeProblem>(() => Prepare(host));

        Assert.Contains(ProfileSettings, problem.Message);
        Assert.Equal(text, host.Files[ProfileSettings]);
        Assert.Empty(host.Writes);
    }

    // Finding the program and signing in

    [Fact]
    public void The_program_is_found_where_npm_puts_it()
    {
        var host = new FakeHost();
        string usual = @"C:\People\Sam\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe";
        host.Files[usual] = "";

        CodePlan plan = Prepare(host, new CodeOptions());

        Assert.Equal(usual, plan.Exe);
    }

    [Fact]
    public void A_program_that_is_nowhere_is_a_plain_problem()
    {
        var problem = Assert.Throws<CodeProblem>(() => Prepare(new FakeHost(), new CodeOptions()));
        Assert.Contains("Claude Code", problem.Message);
    }

    [Fact]
    public void The_sign_in_command_names_the_profile_folder_and_drops_the_key_of_other_tools()
    {
        string command = CodeStart.SignInCommand(Profile);

        Assert.Contains($"$env:CLAUDE_CONFIG_DIR='{Profile}'", command);
        Assert.Contains("$env:ANTHROPIC_API_KEY=$null", command);
        Assert.EndsWith("claude auth login --claudeai", command);
    }

    /// <summary>The operator waits between steps, but only the brain can end a group before it types into a new window.</summary>
    [Fact]
    public void The_brain_is_told_that_VoiceDesk_waits_and_to_look_before_it_types_into_a_new_window()
    {
        Assert.Contains("VoiceDesk waits by itself", CodePrompt.Text);
        Assert.Contains("end the group there, and type into it only after you have seen it", CodePrompt.Text);
    }

    [Fact]
    public void The_child_is_told_to_draw_and_explain_when_the_person_wants_to_be_shown()
    {
        Assert.Contains("You have four tools.", CodePrompt.Text);
        Assert.Contains("asks where something is, how to do something themselves, or to point at or explain what is on the screen, do not click: call draw", CodePrompt.Text);
        Assert.Contains("explain it in your answer", CodePrompt.Text);
        Assert.DoesNotContain('\u2013', CodePrompt.Text);
        Assert.DoesNotContain('\u2014', CodePrompt.Text);
    }

    [Fact]
    public void The_draw_tool_and_the_prompt_agree_on_who_does_the_work()
    {
        // "Work you can do yourself" would keep it from drawing when the person asks how to do it.
        Assert.DoesNotContain("work you can do yourself", Shapes.ToolDescription);
        Assert.Contains("how to do something themselves", Shapes.ToolDescription);
        Assert.Contains("work they want you to do", Shapes.ToolDescription);
    }
}
