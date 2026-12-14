namespace GetStream.Agents.Tests;

public sealed class ResponseTests : IAsyncLifetime
{
    private const string Sessions = "/v1/agents/sessions";
    private const string Responses = Sessions + "/s1/responses";
    private readonly CancellationTokenSource _deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly TaskCompletionSource<Peer> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TestRouter _router = null!;
    private Client _client = null!;
    private Agent _agent = null!;
    private CancellationToken Cancel => _deadline.Token;

    public async ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TestRouter.Patience);
        _router = await TestRouter.StartAsync();
        _router.On("POST", Sessions, 201, Fixtures.Session());
        _router.On("POST", Responses, 202, new { id = "r1", session_id = "s1", status = "running" });
        _router.OnSocket(Sessions + "/s1/events", peer =>
        {
            _connected.SetResult(peer);
            return peer.Closed;
        });
        _client = Fixtures.Client(_router);
        _agent = _client.Agent("support");
    }

    public async ValueTask DisposeAsync()
    {
        await _agent.DisposeAsync();
        _client.Dispose();
        await _router.DisposeAsync();
        _deadline.Dispose();
    }

    [Fact]
    public async Task AChatSendsItsMetadataWithTheOpeningRequest()
    {
        await _agent.ChatAsync(new SessionOptions
        {
            Id = "s1",
            Title = "Shipping",
            Description = "Order status",
            ProjectId = "support",
            Custom = new() { ["ticket"] = 42, ["priority"] = true },
        }, Cancel);

        var body = _router.Only("POST", Sessions).Body!;
        Assert.Equal(("s1", "Shipping", "Order status", "support"),
            (body.Text("id"), body.Text("title"), body.Text("description"), body.Text("project_id")));
        Assert.Equal(42, body["custom"]!["ticket"]!.GetValue<int>());
        Assert.True(body["custom"]!["priority"]!.GetValue<bool>());
    }

    [Fact]
    public async Task StreamsAndWaitFollowTheToolAcrossTurnsWithoutTakingSessionEvents()
    {
        _agent.Tools.Register<Order, string>("track", "Track the order", (order, _) => Task.FromResult($"Shipped {order.Id}"));
        var session = await _agent.ChatAsync(cancellationToken: Cancel);
        var peer = await _connected.Task.WaitAsync(Cancel);
        var response = await session.Responses.CreateAsync("Where is it?", cancellationToken: Cancel);
        var waiting = response.WaitAsync(Cancel);
        await using var chunks = response.TextStreamAsync(Cancel).GetAsyncEnumerator(Cancel);
        var events = response.EventsAsync(Cancel).Select(e => e.Kind).ToArrayAsync(Cancel);

        await peer.SendAsync(new { type = "reasoning_delta", text = "look " });
        await peer.SendAsync(new { type = "responded", turn_id = "a", text = "Checking.", pending_work = true });
        Assert.True(await chunks.MoveNextAsync());
        Assert.Equal("Checking.", chunks.Current);
        Assert.False(waiting.IsCompleted);
        await peer.SendAsync(new { type = "tool_call", name = "track", id = "t1", arguments = new { id = "42" } });
        Assert.Equal("Shipped 42", (await peer.ReceiveAsync("tool_result")).Text("output"));
        await peer.SendAsync(new { type = "tool_ran", name = "track" });
        await peer.SendAsync(new { type = "reasoning_delta", text = "up" });
        await peer.SendAsync(new { type = "response_delta", turn_id = "b", text = "Sent" });
        Assert.True(await chunks.MoveNextAsync());
        Assert.Equal("Sent", chunks.Current);
        await peer.SendAsync(new { type = "responded", turn_id = "b", text = "Sent yesterday." });
        Assert.False(await chunks.MoveNextAsync());

        var final = await waiting;
        Assert.Equal("Checking.\nSent yesterday.", final.Text);
        Assert.Equal("look up", final.Reasoning);
        Assert.False(final.Blocked);
        Assert.False(final.Interrupted);
        Assert.Same(response.Items, final.Items);
        Assert.Equal(final.Text, await response.TextAsync(Cancel));
        string[] expected = ["reasoning_delta", "responded", "tool_ran", "reasoning_delta", "response_delta", "responded"];
        Assert.Equal(expected, await events);
        Assert.Equal(expected, await session.EventsAsync(Cancel).Take(expected.Length).Select(e => e.Kind).ToArrayAsync(Cancel));
    }

    [Fact]
    public async Task ReplacementsAndEarlyFramesSurviveWaitingBeforeStreaming()
    {
        var session = await _agent.ChatAsync(cancellationToken: Cancel);
        var peer = await _connected.Task.WaitAsync(Cancel);
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        _router.On("POST", Responses, _ =>
        {
            posted.SetResult();
            release.Wait(Cancel);
            return new Reply(202, new { id = "r1", session_id = "s1", status = "running" });
        });
        var creating = session.Responses.CreateAsync("Hello", cancellationToken: Cancel);
        try
        {
            await posted.Task.WaitAsync(Cancel);
            await peer.SendAsync(new { type = "response_delta", text = "discard" });
            await peer.SendAsync(new { type = "response_delta", text = "Hi", replace = true });
            Assert.Equal("Hi", (await session.EventsAsync(Cancel).Skip(1).FirstAsync(Cancel)).Text);
        }
        finally
        {
            release.Set();
        }
        var response = await creating;
        await peer.SendAsync(new { type = "response_delta", text = "!" });
        await peer.SendAsync(new { type = "responded", interrupted = true });

        Assert.Equal("Hi!", await response.TextAsync(Cancel));
        Assert.True((await response.WaitAsync(Cancel)).Interrupted);
        Assert.Equal(["discard", "Hi", "!"], await response.TextStreamAsync(Cancel).ToArrayAsync(Cancel));
        Assert.True((await response.EventsAsync(Cancel).LastAsync(Cancel)).Interrupted);
    }

    [Fact]
    public async Task FailedCreatesAndCancelledWaitsDoNotStealTheNextAnswer()
    {
        var session = await _agent.ChatAsync(cancellationToken: Cancel);
        var peer = await _connected.Task.WaitAsync(Cancel);
        _router.On("POST", Responses, 400, Fixtures.Failure("invalid_request", "validation_failed", "missing text"));
        await Assert.ThrowsAsync<RouterException>(() => session.Responses.CreateAsync("", cancellationToken: Cancel));
        _router.On("POST", Responses, request => new Reply(202, new { id = request.Body.Text("text"), session_id = "s1", status = "running" }));
        var first = await session.Responses.CreateAsync("First", cancellationToken: Cancel);
        var second = await session.Responses.CreateAsync("Second", cancellationToken: Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(new CancellationToken(true)));

        await peer.SendAsync(new { type = "blocked" });
        await peer.SendAsync(new { type = "response_delta", text = "Half" });
        await peer.SendAsync(new { type = "interrupted" });
        Assert.True((await first.WaitAsync(Cancel)).Blocked);
        var partial = await second.WaitAsync(Cancel);
        Assert.True(partial.Interrupted);
        Assert.False(partial.Blocked);
        Assert.Equal("Half", partial.Text);
    }

    [Fact]
    public async Task ClosingTheSocketFinishesAnUnansweredTurnAsInterrupted()
    {
        var session = await _agent.ChatAsync(cancellationToken: Cancel);
        var peer = await _connected.Task.WaitAsync(Cancel);
        var response = await session.Responses.CreateAsync("Hi", cancellationToken: Cancel);
        await peer.SendAsync(new { type = "response_delta", text = "One moment" });
        Assert.Equal("One moment", await response.TextStreamAsync(Cancel).FirstAsync(Cancel));
        await session.CloseAsync(Cancel);

        var final = await response.WaitAsync(Cancel);
        Assert.True(final.Interrupted);
        Assert.Equal("One moment", final.Text);
    }

    [Fact]
    public async Task ASlowReaderFailsWithoutTruncatingTheAnswerOrBlockingTheSession()
    {
        var session = await _agent.ChatAsync(cancellationToken: Cancel);
        var peer = await _connected.Task.WaitAsync(Cancel);
        var response = await session.Responses.CreateAsync("Count", cancellationToken: Cancel);
        for (var i = 0; i < 4096; i++)
        {
            await peer.SendAsync(new { type = "response_delta", text = "x" });
        }
        await peer.SendAsync(new { type = "responded" });

        Assert.Equal(new string('x', 4096), await response.TextAsync(Cancel));
        await Assert.ThrowsAsync<InvalidOperationException>(() => response.EventsAsync(Cancel).FirstAsync(Cancel).AsTask());
        await session.CloseAsync(Cancel);
        var buffered = await session.EventsAsync(Cancel).ToArrayAsync(Cancel);
        Assert.Equal(256, buffered.Length);
        Assert.Equal("responded", buffered[^1].Kind);
    }

    [Fact]
    public async Task SocketErrorsReachBothStreamsAndLaterWaits()
    {
        var session = await _agent.ChatAsync(cancellationToken: Cancel);
        var peer = await _connected.Task.WaitAsync(Cancel);
        var response = await session.Responses.CreateAsync("Hi", cancellationToken: Cancel);
        await peer.SendAsync(new
        {
            type = "error",
            error = "provider timed out",
            code = "provider_timeout",
            error_type = "server_error",
            doc_url = "https://docs.example/errors#provider_timeout",
        });

        await Assert.ThrowsAsync<RouterException>(() => response.TextStreamAsync(Cancel).ToArrayAsync(Cancel).AsTask());
        await Assert.ThrowsAsync<RouterException>(() => response.EventsAsync(Cancel).ToArrayAsync(Cancel).AsTask());
        var failure = await Assert.ThrowsAsync<RouterException>(() => response.WaitAsync(Cancel));
        Assert.Equal(("provider_timeout", "server_error", "provider timed out"), (failure.Code, failure.Type, failure.Said));
        Assert.Equal(new Uri("https://docs.example/errors#provider_timeout"), failure.DocUrl);
        Assert.Equal("error", (await session.EventsAsync(Cancel).FirstAsync(Cancel)).Kind);
    }

    [Fact]
    public async Task HttpOnlyHandlesCannotWaitOrStream()
    {
        var response = await _client.Sessions.Responses("s1").CreateAsync("Hi", cancellationToken: Cancel);
        await Assert.ThrowsAsync<ConfigurationException>(() => response.WaitAsync(Cancel));
        await Assert.ThrowsAsync<ConfigurationException>(() => response.TextAsync(Cancel));
        await Assert.ThrowsAsync<ConfigurationException>(() => response.TextStreamAsync(Cancel).ToArrayAsync(Cancel).AsTask());
        await Assert.ThrowsAsync<ConfigurationException>(() => response.EventsAsync(Cancel).ToArrayAsync(Cancel).AsTask());
    }

    private sealed record Order(string Id);
}
