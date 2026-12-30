using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using VoiceDesk.Local;

namespace VoiceDesk.Tests;

// Stand-ins for the model program and its web address. No test in the plain run starts a real program or opens a port.

/// <summary>Pretends to start the model program and counts how often.</summary>
internal sealed class FakeRunner : IRunner
{
    public List<FakeRunning> Started { get; } = new();

    /// <summary>When set, starting fails with these words.</summary>
    public string? Refuse;

    /// <summary>Runs on each start, so a test can make the program die while it loads.</summary>
    public Action<FakeRunning>? OnStart;

    public IRunning Start(LocalSettings settings)
    {
        if (Refuse != null) throw new RunnerProblem(Refuse);
        var running = new FakeRunning(Started.Count + 1);
        Started.Add(running);
        OnStart?.Invoke(running);
        return running;
    }
}

internal sealed class FakeRunning : IRunning
{
    public FakeRunning(int number)
    {
        Address = new Uri($"http://127.0.0.1:{9000 + number}/");
        Key = "key" + number;
    }

    public Uri Address { get; }
    public string Key { get; }
    public bool Alive { get; set; } = true;
    public string LastWords { get; set; } = "";
    public int Stops;

    public void Dispose()
    {
        Stops++;
        Alive = false;
    }
}

/// <summary>Answers like the model program would, without any network, and keeps what it was asked.</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    public sealed record Asked(Uri Address, string? Key, JsonElement Body)
    {
        public List<JsonElement> Messages => Body.GetProperty("messages").EnumerateArray().ToList();

        public string Role(int message) => Messages[message].GetProperty("role").GetString()!;

        /// <summary>All the text of one message, whether it is one text or a list of pieces.</summary>
        public string Text(int message)
        {
            JsonElement content = Messages[message].GetProperty("content");
            if (content.ValueKind == JsonValueKind.String) return content.GetString()!;
            return string.Join("\n", content.EnumerateArray()
                .Where(p => p.GetProperty("type").GetString() == "text")
                .Select(p => p.GetProperty("text").GetString()));
        }

        /// <summary>The pictures of one message, as the addresses they were sent as.</summary>
        public List<string> Pictures(int message)
        {
            JsonElement content = Messages[message].GetProperty("content");
            if (content.ValueKind != JsonValueKind.Array) return new List<string>();
            return content.EnumerateArray()
                .Where(p => p.GetProperty("type").GetString() == "image_url")
                .Select(p => p.GetProperty("image_url").GetProperty("url").GetString()!).ToList();
        }

        public List<string> AllPictures => Enumerable.Range(0, Messages.Count).SelectMany(Pictures).ToList();
    }

    /// <summary>The questions to the model, in order. Health looks are counted apart.</summary>
    public List<Asked> Chats { get; } = new();

    public int Healths;

    /// <summary>The answer to each health look, by its number from 0.</summary>
    public Func<int, HttpStatusCode> Health = _ => HttpStatusCode.OK;

    private readonly Queue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();
    private readonly TaskCompletionSource _hanging = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Done when a question hangs in the server, waiting to be stopped.</summary>
    public Task Hanging => _hanging.Task;

    /// <summary>The body the model program sends for one answer.</summary>
    public static string Reply(string? content, string finish = "stop", int prompt = 100, int completion = 10, int cached = 0) =>
        JsonSerializer.Serialize(new
        {
            choices = new[] { new { index = 0, finish_reason = finish, message = new { role = "assistant", content } } },
            usage = new
            {
                prompt_tokens = prompt,
                completion_tokens = completion,
                total_tokens = prompt + completion,
                prompt_tokens_details = new { cached_tokens = cached },
            },
        });

    /// <summary>A click the way the model writes it, on its grid from 0 to 1000.</summary>
    public static string Click(int x, int y, string words = "Action: Click it.") =>
        words + "\n<tool_call>\n{\"name\": \"computer_use\", \"arguments\": {\"action\": \"left_click\", \"coordinate\": [" + x + ", " + y + "]}}\n</tool_call>";

    public FakeServer Say(string? content, string finish = "stop", int prompt = 100, int completion = 10, int cached = 0) =>
        Send(HttpStatusCode.OK, Reply(content, finish, prompt, completion, cached));

    public FakeServer Send(HttpStatusCode status, string body)
    {
        _answers.Enqueue(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        return this;
    }

    /// <summary>The next question finds nobody listening.</summary>
    public FakeServer Break() =>
        Throw(new HttpRequestException("No connection could be made because the target machine actively refused it."));

    public FakeServer Throw(Exception error)
    {
        _answers.Enqueue(_ => throw error);
        return this;
    }

    /// <summary>The next question gets no answer until it is stopped.</summary>
    public FakeServer Hang()
    {
        _answers.Enqueue(async stop =>
        {
            _hanging.TrySetResult();
            await Task.Delay(Timeout.Infinite, stop);
            throw new InvalidOperationException("not reached");
        });
        return this;
    }

    /// <summary>The next question waits until the test gives its answer.</summary>
    public TaskCompletionSource<string> Hold()
    {
        var body = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answers.Enqueue(async stop =>
        {
            _hanging.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(await body.Task.WaitAsync(stop)) };
        });
        return body;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        if (request.RequestUri!.AbsolutePath == "/health")
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return new HttpResponseMessage(Health(Healths++)) { Content = new StringContent("{}") };
        }

        Assert.Equal(HttpMethod.Post, request.Method);
        string body = await request.Content!.ReadAsStringAsync(stop);
        using JsonDocument doc = JsonDocument.Parse(body);
        Chats.Add(new Asked(request.RequestUri, request.Headers.Authorization?.Parameter, doc.RootElement.Clone()));
        return _answers.Count > 0
            ? await _answers.Dequeue()(stop)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply("Done.")) };
    }
}
