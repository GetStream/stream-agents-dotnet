using System.Runtime.CompilerServices;
using GetStream.Agents.Models;

namespace GetStream.Agents;

/// <summary>One answer, including any follow-up after tools finish.</summary>
/// <param name="Text">The answer's nonempty steps, separated by newlines.</param>
/// <param name="Reasoning">Reasoning streamed while answering.</param>
/// <param name="Blocked">Whether the router blocked the request.</param>
/// <param name="Interrupted">Whether the answer was interrupted or the session ended first.</param>
/// <param name="Items">The same persisted items as on the response handle.</param>
public sealed record FinalResponse(string Text, string Reasoning, bool Blocked, bool Interrupted, Items Items);

/// <summary>
/// One turn, and a way to wait for or stream its answer.
/// </summary>
/// <remarks>
/// <see cref="Responses.CreateAsync"/> returns once the agent has started answering rather
/// than when it has finished. Waiting and streaming need a live <see cref="Session"/>.
/// <see cref="Items"/> reads what has been written down even without a socket.
/// </remarks>
public sealed class Response
{
    private readonly LiveTurn? _turn;

    internal Response(Client client, AgentResponse created, LiveTurn? turn)
    {
        _turn = turn;
        Created = created;
        Items = new Items(client, created.SessionId, created.Id);
    }

    /// <summary>What the router said when it accepted the turn.</summary>
    public AgentResponse Created { get; }

    /// <summary>
    /// The backend's id for this turn, empty for a session that records nothing. It is not
    /// the <c>turn_id</c> socket events carry.
    /// </summary>
    public string Id => Created.Id;

    /// <summary>Where the turn had got to when it was accepted.</summary>
    public string Status => Created.Status;

    /// <summary>What this one turn was made of.</summary>
    public Items Items { get; }

    /// <summary>Waits for the full answer. Safe to call again after streaming.</summary>
    public Task<FinalResponse> WaitAsync(CancellationToken cancellationToken = default) =>
        Live.WaitAsync(Items, cancellationToken);

    /// <summary>Waits for the full text of the answer.</summary>
    public async Task<string> TextAsync(CancellationToken cancellationToken = default) =>
        (await WaitAsync(cancellationToken).ConfigureAwait(false)).Text;

    /// <summary>Follows this turn through its final event without reading from <see cref="Session.EventsAsync"/>.</summary>
    /// <remarks>Each reader starts at the beginning. Falling more than 4096 events behind fails that reader, not the answer.</remarks>
    public IAsyncEnumerable<SessionEvent> EventsAsync(CancellationToken cancellationToken = default) =>
        Live.EventsAsync(cancellationToken);

    /// <summary>Yields text deltas, or the final text once for a step with no deltas.</summary>
    /// <remarks>For replacements, use <see cref="EventsAsync"/> to see the frame's <c>replace</c> flag or <see cref="TextAsync"/> for the corrected text.</remarks>
    public async IAsyncEnumerable<string> TextStreamAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var yielded = false;
        await foreach (var happened in EventsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (happened.Kind == "response_delta" && happened.Text.Length > 0)
            {
                yielded = true;
                yield return happened.Text;
            }
            else if (happened.Kind == "responded")
            {
                if (!yielded && happened.Text.Length > 0)
                {
                    yield return happened.Text;
                }
                yielded = false;
            }
        }
    }

    private LiveTurn Live => _turn ?? throw new ConfigurationException(
        "cannot wait for or stream a response without a live session; open or resume a session, or read response.Items instead");
}

/// <summary>
/// The things one or more turns were made of, in the order they happened.
/// </summary>
/// <remarks>
/// Read rather than watched: this is what the backend wrote down, so it reads the same
/// whether the conversation is still going or ended last week. Deltas are not here; a
/// hundred fragments of one sentence are the sentence.
/// </remarks>
public sealed class Items
{
    /// <summary>How many items are read per request while unwinding.</summary>
    public const int Page = 200;

    // As many as the router hands over at once.
    private const int Ceiling = 1000;

    private readonly Client _client;
    private readonly string _sessionId;
    private readonly string _responseId;

    internal Items(Client client, string sessionId, string responseId = "")
    {
        _client = client;
        _sessionId = sessionId;
        _responseId = responseId;
    }

    /// <summary>Every item, oldest first, fetched a page at a time.</summary>
    public async IAsyncEnumerable<AgentResponseItem> UnwindAsync(
        int page = Page,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        page = Math.Clamp(page <= 0 ? Page : page, 1, Ceiling);
        string? cursor = null;
        while (true)
        {
            var read = await ListAsync(page, cursor, cancellationToken).ConfigureAwait(false);
            foreach (var item in read.Items)
            {
                yield return item;
            }
            if (!read.HasMore || read.NextCursor is not { Length: > 0 } next)
            {
                yield break;
            }
            cursor = next;
        }
    }

    /// <summary>
    /// One page of items, for a caller doing its own paging. A null limit leaves the router's
    /// own; a null cursor is the first page, and the page's <c>NextCursor</c> the next.
    /// </summary>
    public Task<AgentResponseItemPage> ListAsync(int? limit = null, string? cursor = null, CancellationToken cancellationToken = default) =>
        _client.GetAsync<AgentResponseItemPage>(
            $"/v1/agents/sessions/{Client.Escape(_sessionId)}/responses/items",
            new Dictionary<string, string?>
            {
                ["response_id"] = Client.Blank(_responseId),
                ["limit"] = Client.Number(limit),
                ["cursor"] = Client.Blank(cursor),
            },
            cancellationToken);

    /// <summary>Everything in one list, for a conversation short enough to hold.</summary>
    public async Task<List<AgentResponseItem>> AllAsync(CancellationToken cancellationToken = default)
    {
        var all = new List<AgentResponseItem>();
        await foreach (var item in UnwindAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            all.Add(item);
        }
        return all;
    }
}

/// <summary>
/// A session's turns.
/// </summary>
/// <remarks>
/// <see cref="Items"/> here is the whole conversation flattened, which is how it reads and
/// how it gets rendered. A single turn's items come off the <see cref="Response"/> that
/// <see cref="CreateAsync"/> returns.
/// </remarks>
public sealed class Responses
{
    private const int MaxPending = 256;
    private readonly Client _client;
    private readonly string _sessionId;
    private readonly Lock _lock = new();
    private readonly List<LiveTurn> _pending = [];
    private readonly SemaphoreSlim? _creating;
    private bool _ended;

    internal Responses(Client client, string sessionId, bool live = false)
    {
        _client = client;
        _sessionId = sessionId;
        _creating = live ? new SemaphoreSlim(1, 1) : null;
        Items = new Items(client, sessionId);
    }

    /// <summary>Everything the conversation was made of.</summary>
    public Items Items { get; }

    /// <summary>
    /// Asks the agent something and names the turn it answers as.
    /// </summary>
    /// <remarks>
    /// An incognito session records nothing, so the turn it hands back has no id: there is
    /// nothing to read back afterwards, which is what incognito means. Live answers follow
    /// requests in order. When other writers share the session, use <see cref="Session.EventsAsync"/>
    /// instead: socket frames do not carry the HTTP response id.
    /// </remarks>
    /// <param name="text">What to answer.</param>
    /// <param name="images">Images to show the agent with it.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public Task<Response> CreateAsync(string text, IReadOnlyList<ImageSource>? images = null, CancellationToken cancellationToken = default) =>
        AnswerAsync(text, images, null, cancellationToken);

    /// <summary><see cref="Dispatch.AnswerAsync"/>'s way in.</summary>
    /// <param name="text">What to answer.</param>
    /// <param name="images">Images to show the agent with it.</param>
    /// <param name="requestId">
    /// The request id of the inbound message being answered, kept with its images. Null generates
    /// one for a question of text alone; one with images goes without.
    /// </param>
    /// <param name="cancellationToken">Stops waiting.</param>
    internal async Task<Response> AnswerAsync(string text, IReadOnlyList<ImageSource>? images, string? requestId, CancellationToken cancellationToken)
    {
        var media = images is { Count: > 0 };
        var request = new CreateResponseRequest
        {
            Text = text,
            Images = media ? [.. images!] : null,
            RequestId = Client.Blank(requestId) ?? (media ? null : Guid.NewGuid().ToString("N")),
        };
        // Serialize only submission, not generation. The socket can answer before the
        // HTTP receipt arrives, so register in the same order as the requests go out.
        if (_creating is not null)
        {
            await _creating.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        LiveTurn? turn = null;
        try
        {
            turn = _creating is null ? null : Watch();
            var created = await _client.PostAsync<AgentResponse>(
                $"/v1/agents/sessions/{Client.Escape(_sessionId)}/responses", request, cancellationToken).ConfigureAwait(false);
            return new Response(_client, created, turn);
        }
        catch
        {
            if (turn is not null)
            {
                lock (_lock)
                {
                    _pending.Remove(turn);
                }
            }
            throw;
        }
        finally
        {
            _creating?.Release();
        }
    }

    private LiveTurn? Watch()
    {
        lock (_lock)
        {
            if (_ended)
            {
                return null;
            }
            if (_pending.Count >= MaxPending)
            {
                throw new InvalidOperationException($"the session already has {MaxPending} unanswered requests");
            }
            var turn = new LiveTurn();
            _pending.Add(turn);
            return turn;
        }
    }

    internal void Observe(SessionEvent happened)
    {
        lock (_lock)
        {
            // A socket turn_id is not a response id and can change after a tool. Follow
            // requests in order, advancing only once the whole answer has settled.
            if (_pending.Count != 0 && _pending[0].Observe(happened))
            {
                _pending.RemoveAt(0);
            }
        }
    }

    internal void End()
    {
        lock (_lock)
        {
            _ended = true;
            foreach (var turn in _pending)
            {
                turn.Observe(null);
            }
            _pending.Clear();
        }
    }

    /// <summary>
    /// A page of the turns so far, oldest first. A null limit leaves the router's own; a null
    /// cursor is the first page, and the page's <c>NextCursor</c> the next.
    /// </summary>
    public Task<AgentResponsePage> ListAsync(int? limit = null, string? cursor = null, CancellationToken cancellationToken = default) =>
        _client.GetAsync<AgentResponsePage>(
            $"/v1/agents/sessions/{Client.Escape(_sessionId)}/responses",
            new Dictionary<string, string?>
            {
                ["limit"] = Client.Number(limit),
                ["cursor"] = Client.Blank(cursor),
            },
            cancellationToken);

    /// <summary>Goes back to a response and carries on from there.</summary>
    public Task RewindAsync(Response to, CancellationToken cancellationToken = default) =>
        RewindAsync(to.Id, cancellationToken);

    /// <summary>Goes back to the response an item belongs to.</summary>
    public Task RewindAsync(AgentResponseItem to, CancellationToken cancellationToken = default) =>
        RewindAsync(to.ResponseId, cancellationToken);

    /// <summary>
    /// Goes back to a response, by its id, and carries on from there.
    /// </summary>
    /// <remarks>
    /// The reply being spoken is abandoned and the conversation continues as though nothing
    /// after that response had been said. The response itself is kept. A conversation kept
    /// in Stream Chat cannot be rewound, because its transcript lives there; fork it at the
    /// response instead, with <see cref="ForkOptions.ResponseId"/>.
    /// </remarks>
    public Task RewindAsync(string responseId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(responseId))
        {
            throw new ConfigurationException(
                "that response has no id, which is what a session that records nothing hands back; there is nothing to rewind to");
        }
        return _client.PostAsync($"/v1/agents/sessions/{Client.Escape(_sessionId)}/rewind",
            new RewindSessionRequest { ResponseId = responseId }, cancellationToken);
    }
}
