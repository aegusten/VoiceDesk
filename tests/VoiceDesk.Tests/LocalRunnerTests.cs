using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using VoiceDesk.Local;

namespace VoiceDesk.Tests;

/// <summary>
/// The part that starts the model program. The program itself is never started here: small Windows
/// tools without a window stand in for it (ping to this PC itself, and cmd to echo one line).
/// </summary>
public class LocalRunnerTests
{
    private static readonly Uri Address = new("http://127.0.0.1:1/");

    private static string System32(string file) => Path.Combine(Environment.SystemDirectory, file);

    private static async Task<bool> Until(Func<bool> done, int seconds = 10)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) return false;
            await Task.Delay(50);
        }
        return true;
    }

    [Fact]
    public void The_program_is_told_the_files_its_own_address_and_its_room()
    {
        var settings = new LocalSettings
        {
            Runner = @"D:\x\tools\llama\llama-server.exe",
            Model = @"D:\x\models\a model.gguf",
            Vision = @"D:\x\models\vision.gguf",
            ContextTokens = 8192,
            GpuLayers = 99,
        };

        Assert.Equal(new[]
        {
            "-m", @"D:\x\models\a model.gguf", "--mmproj", @"D:\x\models\vision.gguf",
            "--host", "127.0.0.1", "--port", "5123",
            "-c", "8192", "-ngl", "99", "-np", "1",
        }, LlamaRunner.Arguments(settings, 5123));
    }

    [Fact]
    public void More_arguments_from_the_settings_come_last_and_as_they_are()
    {
        var settings = new LocalSettings { ContextTokens = 4096, GpuLayers = 20 };
        settings.MoreArguments.AddRange(new[] { "--image-min-tokens", "1024" });

        IReadOnlyList<string> arguments = LlamaRunner.Arguments(settings, 80);

        Assert.Equal(new[] { "--image-min-tokens", "1024" }, arguments.TakeLast(2));
        Assert.Contains("4096", arguments);
        Assert.Contains("20", arguments);
    }

    [Fact]
    public void The_address_is_never_one_that_others_can_reach()
    {
        IReadOnlyList<string> arguments = LlamaRunner.Arguments(new LocalSettings(), 80);
        Assert.Equal("127.0.0.1", arguments[arguments.ToList().IndexOf("--host") + 1]);
        Assert.DoesNotContain("0.0.0.0", arguments);
    }

    [Fact]
    public void A_free_port_can_be_taken_right_away()
    {
        int port = LlamaRunner.FreePort();
        Assert.InRange(port, 1024, 65535);

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        listener.Stop();
    }

    [Theory]
    [InlineData(@"X:\no such folder\llama-server.exe")]
    [InlineData("")]
    public void A_program_that_cannot_be_started_is_told_in_plain_words(string program)
    {
        RunnerProblem problem = Assert.Throws<RunnerProblem>(() => LlamaRunner.Launch(program, new[] { "-m", "x" }, Address, "k"));
        Assert.StartsWith("The model program could not be started", problem.Message);
        Assert.DoesNotContain("   at ", problem.Message);
        if (program.Length > 0) Assert.Contains(program, problem.Message);
    }

    [Fact]
    public async Task A_started_program_is_alive_and_dispose_stops_it()
    {
        // Pings this PC itself for a minute at most. No window, no network beyond this PC.
        LlamaProcess running = LlamaRunner.Launch(System32("PING.EXE"), new[] { "-n", "60", "127.0.0.1" }, Address, "k");
        int id = running.Id;
        try
        {
            Assert.True(running.Alive);
            Assert.True(running.TiedToUs, "the process was not put in a job that ends it with us");
            Assert.Equal(Address, running.Address);
            Assert.Equal("k", running.Key);
            Assert.True(await Until(() => running.LastWords.Contains("127.0.0.1")), "its lines were not kept: " + running.LastWords);
        }
        finally
        {
            running.Dispose();
        }

        Assert.False(running.Alive);
        Assert.True(await Until(() => Gone(id)), "the process is still there");
        running.Dispose();
    }

    [Fact]
    public async Task The_program_ends_by_itself_when_the_tie_to_us_is_cut()
    {
        // What Windows does when VoiceDesk ends in any way: the last handle to the job closes.
        // Nothing here kills the process, so only the job can have ended it.
        using LlamaProcess running = LlamaRunner.Launch(System32("PING.EXE"), new[] { "-n", "60", "127.0.0.1" }, Address, "k");
        int id = running.Id;
        Assert.True(running.Alive);

        running.CutTie();

        Assert.True(await Until(() => Gone(id)), "the process outlived its job");
    }

    [Fact]
    public async Task A_program_that_ends_by_itself_is_seen_as_dead_and_its_last_lines_are_kept()
    {
        using LlamaProcess running = LlamaRunner.Launch(System32("cmd.exe"),
            new[] { "/c", "echo one& echo two& echo three& echo four& echo five& echo six& echo seven& echo the last line" }, Address, "k");

        Assert.True(await Until(() => !running.Alive), "it never ended");
        Assert.True(await Until(() => running.LastWords.Contains("the last line")), running.LastWords);
        Assert.DoesNotContain("one", running.LastWords);
    }

    [Fact]
    public async Task The_key_reaches_the_program_through_its_environment_and_not_its_command_line()
    {
        using LlamaProcess running = LlamaRunner.Launch(System32("cmd.exe"), new[] { "/c", "echo key=%LLAMA_API_KEY%" }, Address, "s3cret-key");
        Assert.True(await Until(() => running.LastWords.Contains("key=s3cret-key")), running.LastWords);
    }

    [Theory]
    [InlineData("_API_KEY")]
    [InlineData("_TOKEN")]
    [InlineData("_SECRET")]
    public async Task Keys_of_other_services_are_not_handed_to_the_program(string ending)
    {
        // A name no other test reads, so setting it here disturbs nobody.
        string name = "VOICEDESK_TEST_" + Guid.NewGuid().ToString("N").ToUpperInvariant() + ending;
        Environment.SetEnvironmentVariable(name, "paid-for");
        try
        {
            using LlamaProcess running = LlamaRunner.Launch(System32("cmd.exe"),
                new[] { "/c", $"echo other=[%{name}%] own=[%LLAMA_API_KEY%]" }, Address, "own-key");
            Assert.True(await Until(() => running.LastWords.Contains("own=[own-key]")), running.LastWords);
            Assert.DoesNotContain("paid-for", running.LastWords);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private static bool Gone(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
