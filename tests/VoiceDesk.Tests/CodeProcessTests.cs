using VoiceDesk.Claude;

namespace VoiceDesk.Tests;

/// <summary>
/// The real child process, tried on the command prompt of Windows instead of Claude Code: no window,
/// no network, no model.
/// </summary>
public class CodeProcessTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    private static string Prompt => Environment.GetEnvironmentVariable("ComSpec") ?? @"C:\Windows\System32\cmd.exe";

    private static async Task<List<string>> ReadAll(ICodeChild child)
    {
        using var limit = new CancellationTokenSource(Soon);
        var lines = new List<string>();
        while (await child.ReadAsync(limit.Token) is string line) lines.Add(line);
        return lines;
    }

    [Fact]
    public async Task The_child_gets_the_planned_environment_and_nothing_this_process_has_on_top()
    {
        // A made-up variable in this very process: a child that inherits by default would see it.
        const string Ours = "ANTHROPIC_VOICEDESK_MADE_UP";
        Environment.SetEnvironmentVariable(Ours, "made-up");
        try
        {
            var host = new CodeHost();
            Assert.Contains(Ours, host.Environment.Keys);
            IReadOnlyDictionary<string, string> planned = CodeStart.ChildEnvironment(host.Environment, @"C:\People\Sam\profile");
            var plan = new CodePlan(Prompt, ["/d", "/c", "set"], planned, Path.GetTempPath());

            ICodeChild child = new CodeLauncher().Start(plan);
            List<string> lines = await ReadAll(child);

            // Only the names are looked at, so that no value of this PC lands in a test report.
            string[] names = lines.Where(line => line.Contains('=')).Select(line => line[..line.IndexOf('=')]).ToArray();
            Assert.DoesNotContain(names, name => name.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(names, name => name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) && !name.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase) && !name.Equals("CLAUDE_CODE_GIT_BASH_PATH", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("CLAUDE_CONFIG_DIR", names, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("MCP_TOOL_TIMEOUT", names, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(@"CLAUDE_CONFIG_DIR=C:\People\Sam\profile", lines, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Ours, null);
        }
    }

    [Fact]
    public async Task An_empty_argument_reaches_the_child_as_an_empty_argument()
    {
        // The command line of Claude Code holds one: --tools "".
        string script = Path.Combine(Path.GetTempPath(), $"voicedesk-args-{Guid.NewGuid():N}.cmd");
        await File.WriteAllTextAsync(script, "@echo off\r\necho [%~1][%~2][%~3]\r\n");
        try
        {
            var plan = new CodePlan(Prompt, ["/d", "/c", script, "--tools", "", "mcp__desk__*"], new CodeHost().Environment, Path.GetTempPath());

            List<string> lines = await ReadAll(new CodeLauncher().Start(plan));

            Assert.Contains("[--tools][][mcp__desk__*]", lines);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task Lines_go_in_and_come_out_and_the_child_can_be_ended()
    {
        var plan = new CodePlan(Prompt, ["/d", "/q", "/k", "prompt $G"], new CodeHost().Environment, Path.GetTempPath());
        ICodeChild child = new CodeLauncher().Start(plan);
        try
        {
            Assert.False(child.HasEnded);

            child.Write("echo marker-123");
            using var limit = new CancellationTokenSource(Soon);
            string? line;
            do line = await child.ReadAsync(limit.Token);
            while (line != null && !line.EndsWith("marker-123", StringComparison.Ordinal));
            Assert.NotNull(line);

            child.Kill();
            child.Kill();

            // Reading comes to its end instead of waiting forever.
            await ReadAll(child);
            Assert.True(child.HasEnded);
            Assert.ThrowsAny<Exception>(() =>
            {
                // A pipe to a dead child may take one more line before it says so.
                for (int i = 0; i < 50; i++) child.Write("echo too late");
            });
        }
        finally
        {
            child.Kill();
        }
    }

    [Fact]
    public void A_program_that_is_not_there_cannot_be_started()
    {
        var plan = new CodePlan(@"C:\No\Such\Folder\claude.exe", [], new CodeHost().Environment, Path.GetTempPath());

        Assert.ThrowsAny<Exception>(() => new CodeLauncher().Start(plan));
    }

    [Fact]
    public void The_real_host_reads_and_writes_plain_files_without_a_mark_in_front()
    {
        var host = new CodeHost();
        string folder = Path.Combine(Path.GetTempPath(), $"voicedesk-host-{Guid.NewGuid():N}", "deep");
        string file = Path.Combine(folder, "settings.json");
        try
        {
            Assert.False(host.FileExists(file));
            host.MakeFolder(folder);
            host.MakeFolder(folder);
            host.WriteText(file, "{\"имя\":1}");

            Assert.True(host.FileExists(file));
            Assert.Equal("{\"имя\":1}", host.ReadText(file));
            Assert.Equal((byte)'{', File.ReadAllBytes(file)[0]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }
}
