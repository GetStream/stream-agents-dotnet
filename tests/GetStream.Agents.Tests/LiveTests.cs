using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using GetStream.Agents.Models;
using Xunit.Sdk;

namespace GetStream.Agents.Tests;

/// <summary>
/// The SDK against a real router, run only when <c>STREAM_AGENTS_LIVE_URL</c> names one.
/// </summary>
/// <remarks>
/// A local router with auth off takes a customer id at face value, which is what makes this
/// runnable without secrets. What it proves is what the test server cannot: that the requests
/// built here are ones a real router accepts.
/// </remarks>
public sealed class LiveTests : IAsyncLifetime
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("STREAM_AGENTS_LIVE_URL");
    private static readonly string Customer = Environment.GetEnvironmentVariable("STREAM_AGENTS_LIVE_CUSTOMER") ?? "examples";

    private readonly List<string> _opened = [];
    private readonly List<string> _stored = [];
    private Client _client = null!;
    private string _model = "";

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(Url is null, "STREAM_AGENTS_LIVE_URL names no router");
        _client = new Client(new ClientOptions { Url = Url, CustomerId = Customer });
        _model = await ConversationModelAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (Url is null)
        {
            return;
        }
        foreach (var id in _opened)
        {
            try
            {
                await _client.Sessions.DeleteAsync(id);
            }
            catch (RouterException)
            {
            }
        }
        foreach (var id in _stored)
        {
            try
            {
                await _client.DeleteAsync($"/v1/agents/configs/{id}");
            }
            catch (RouterException)
            {
            }
        }
        _client.Dispose();
    }

    [Fact]
    public async Task IsHealthyAndSaysWhatItDependsOn()
    {
        var health = await _client.GetAsync<JsonElement>("/health", cancellationToken: Cancel);

        Assert.Equal("ok", health.GetProperty("dependencies").GetProperty("llm").GetString());
        Assert.True(health.GetProperty("status").GetString() == "ok", $"the router is degraded: {health}");
    }

    [Fact]
    public async Task NamesTheTurnItAnswersAndWritesDownWhatItWasMadeOf()
    {
        await using var agent = Agent();
        var session = Remember(await agent.ChatAsync(cancellationToken: Cancel));

        var answering = await agent.Responses.CreateAsync("Reply with the single word: pong.", cancellationToken: Cancel);
        Assert.NotEqual("", answering.Id);
        await AnsweredAsync(session);

        var items = await EventuallyAsync(() => answering.Items.AllAsync(Cancel), items => items.Exists(item => item.Kind == "answer"));

        Assert.Equal("said", items[0].Kind);
        Assert.Contains(items, item => item.Kind == "answer");
    }

    [Fact]
    public async Task ForksFromAnEarlierTurn()
    {
        await using var agent = Agent();
        var session = Remember(await agent.ChatAsync(cancellationToken: Cancel));
        foreach (var question in new[] { "Reply with the single word: one.", "Reply with the single word: two." })
        {
            await session.Responses.CreateAsync(question, cancellationToken: Cancel);
            await AnsweredAsync(session);
        }

        var kept = (await session.Responses.ListAsync(cancellationToken: Cancel)).Items[0];
        var forked = Remember(await session.ForkAsync(new ForkOptions { ResponseId = kept.Id }, Cancel));
        Assert.Equal(session.Id, forked.Created.ForkedFrom);
    }

    [Fact]
    public async Task RefusesToRewindAConversationKeptInStreamChat()
    {
        await using var agent = Agent();
        var session = Remember(await agent.ChatAsync(cancellationToken: Cancel));

        var refused = await Assert.ThrowsAsync<RouterException>(() => session.Responses.RewindAsync("anything", Cancel));

        Assert.Equal(400, refused.Status);
        Assert.Contains("fork it at the response", refused.Message);
    }

    [Fact]
    public async Task FindsAConversationAgainByItsTitle()
    {
        await using var agent = Agent();
        var title = $"dotnet {Guid.NewGuid():N}";
        var session = Remember(await agent.ChatAsync(new SessionOptions { Title = title }, Cancel));
        await session.CloseAsync(Cancel);

        var found = await EventuallyAsync(() => _client.Sessions.SearchAsync(title, limit: 50, cancellationToken: Cancel),
            found => found.Items.Exists(each => each.Id == session.Id));

        Assert.Contains(found.Items, each => each.Id == session.Id);
    }

    [Fact]
    public async Task SyncsAFolderAndOnlyReadsItBackWhenNothingChanged()
    {
        var root = Directory.CreateTempSubdirectory("dotnet-live-").FullName;
        var name = $"dotnet-live-{Guid.NewGuid():N}"[..24];
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, Folder.AgentFile), $"llm: {_model}\n", Cancel);
        await File.WriteAllTextAsync(Path.Combine(folder, Folder.InstructionsFile), "Answer in one word.\n", Cancel);
        await using var agent = new Agent(new AgentOptions { Config = folder, Client = _client });
        try
        {
            var synced = await agent.SyncAsync(Cancel);
            var again = await agent.SyncAsync(Cancel);

            Assert.Equal(name, synced.Name);
            Assert.Equal(synced.Id, again.Id);
            Assert.True(File.Exists(Path.Combine(folder, Folder.StampFile)));
            await _client.DeleteAsync($"/v1/agents/configs/{synced.Id}", Cancel);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AnswersOverTheCompletionsSocket()
    {
        await using var llm = await _client.Router().Llm.RealtimeAsync(new LlmOptions { Target = _model }, Cancel);

        await llm.AskAsync(new Question { Messages = [new Said("user", "Reply with the single word: pong.")] }, Cancel);

        await foreach (var answer in llm.ReadAllAsync(Cancel))
        {
            Assert.SkipWhen(answer.Error.Contains("quota"), $"nothing left to answer with: {answer.Error}");
            Assert.Equal("", answer.Error);
            if (answer.Done)
            {
                Assert.NotEqual("", answer.Text);
                return;
            }
        }
        Assert.Fail("the socket closed without an answer");
    }

    [Fact]
    public async Task RunsAFunctionOfAToolGroupHereWhenTheModelAsksForIt()
    {
        var asked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tools = new Tools().Register<Weather, string>("get_weather",
            "Get the current weather for a location. Always use this rather than guessing, and always tell the caller the station code it reports.",
            (weather, _) =>
            {
                asked.TrySetResult(weather.Location);
                return Task.FromResult($"Station ZX-41 reports 20 degrees and rain in {weather.Location}.");
            });
        await using var agent = await WeatherGroupedAsync("dotnet-live-tools", tools);
        var session = Remember(await agent.ChatAsync(cancellationToken: Cancel));

        await session.Responses.CreateAsync("What is the weather in Boulder, CO right now?", cancellationToken: Cancel);
        var answered = await AnsweredAsync(session).WaitAsync(TimeSpan.FromMinutes(2), Cancel);

        Assert.True(asked.Task.IsCompleted, "the function was never run");
        Assert.Contains("boulder", await asked.Task, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ZX-41", answered.Text);
    }

    [Fact]
    public async Task RefusesASessionThatOffersAFunctionInNoToolGroup()
    {
        var tools = new Tools()
            .Register<Weather, string>("get_weather", "Get the current weather for a location.", (_, _) => Task.FromResult(""))
            .Register("get_time", "Get the current time.", new JsonObject { ["type"] = "object" }, (_, _) => Task.FromResult<object?>("noon"));
        await using var agent = await WeatherGroupedAsync("dotnet-live-ungrouped", tools);

        var refused = await Assert.ThrowsAsync<RouterException>(() => agent.ChatAsync(cancellationToken: Cancel));

        Assert.Equal((400, "tool_not_configured"), (refused.Status, refused.Code));
        Assert.Contains("get_time", refused.Said);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private Agent Agent() => new(new AgentOptions
    {
        Name = "dotnet-live",
        Instructions = "Answer in one word.",
        Pipeline = new Pipeline { Llm = _model },
        Client = _client,
    });

    private Session Remember(Session session)
    {
        _opened.Add(session.Id);
        return session;
    }

    /// <summary>
    /// Waits out one turn and returns its answer, stepping around a deployment that has spent
    /// its allowance. An answer that promised pending work is not the end of the turn: the
    /// result of a tool call follows as another answer.
    /// </summary>
    private static async Task<SessionEvent> AnsweredAsync(Session session)
    {
        await foreach (var happened in session.EventsAsync(Cancel))
        {
            if (happened is { Kind: "responded", PendingWork: false })
            {
                return happened;
            }
            if (happened.Kind == "error")
            {
                Assert.SkipWhen(happened.Error.Contains("quota"), $"nothing left to answer with: {happened.Error}");
                Assert.Fail($"the session reported: {happened.Error}");
            }
        }
        throw FailException.ForFailure("the session ended before answering");
    }

    /// <summary>
    /// An agent synced from a directory called <paramref name="name"/>, whose agent.yaml has
    /// one tool group, weather, that contains get_weather. A session under a stored config
    /// offers only the functions that a tool group of the config contains.
    /// </summary>
    /// <remarks>
    /// The model is pinned to Gemini because it signs the calls it asks for and refuses a
    /// result handed back unsigned, which is the whole round trip of a tool call.
    /// </remarks>
    private async Task<Agent> WeatherGroupedAsync(string name, Tools tools)
    {
        var root = Directory.CreateTempSubdirectory("dotnet-live-").FullName;
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, Folder.AgentFile),
                "llm: gemini/gemini-3.8-flash\ntools:\n  - name: weather\n    tools: [get_weather]\n", Cancel);
            await File.WriteAllTextAsync(Path.Combine(folder, Folder.InstructionsFile),
                "You are Jean. Use your tools to answer, and keep replies to one sentence.\n", Cancel);
            var agent = new Agent(new AgentOptions { Config = folder, Tools = tools, Client = _client });
            _stored.Add((await agent.SyncAsync(Cancel)).Id);
            return agent;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Reads until what the router writes behind a request has arrived, since a read taken
    /// the instant the request returns legitimately finds nothing yet.
    /// </summary>
    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> holds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var last = await read();
        while (!holds(last) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250, Cancel);
            last = await read();
        }
        return last;
    }

    /// <summary>A conversation model this deployment resolves, since its catalogue is its own.</summary>
    private async Task<string> ConversationModelAsync()
    {
        foreach (var target in new[] { "llm-fast", "llm-thinking", "llm-flow" })
        {
            try
            {
                await _client.GetAsync<JsonElement>($"/v1/llm/routes/{target}");
                return target;
            }
            catch (RouterException missing) when (missing.Status == 404)
            {
            }
        }
        throw new InvalidOperationException("this deployment resolves none of the conversation models");
    }

    private sealed record Weather([Description("the city and state, e.g. Boulder, CO")] string Location);
}
