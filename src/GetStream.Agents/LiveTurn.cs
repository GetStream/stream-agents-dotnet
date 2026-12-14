using System.Runtime.CompilerServices;
using System.Text;

namespace GetStream.Agents;

/// <summary>One socket writer, independent stream readers and a result that outlives them.</summary>
internal sealed class LiveTurn
{
    private const int Capacity = 4096;
    private readonly Lock _lock = new();
    private readonly List<SessionEvent> _events = [];
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _step = new();
    private readonly StringBuilder _reasoning = new();
    private readonly TaskCompletionSource<SessionEvent?> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? _next;
    private int _count;

    internal async Task<FinalResponse> WaitAsync(Items items, CancellationToken cancellationToken)
    {
        var last = await _end.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new FinalResponse(_text.ToString(), _reasoning.ToString(), last?.Kind == "blocked",
            last is null or { Kind: "interrupted" } or { Interrupted: true }, items);
    }

    internal async IAsyncEnumerable<SessionEvent> EventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var cursor = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SessionEvent? next = null;
            Task? wait = null;
            lock (_lock)
            {
                if (_count - cursor > Capacity)
                {
                    throw new InvalidOperationException("the response event buffer is full; use WaitAsync for the complete answer");
                }
                if (cursor < _count)
                {
                    next = _events[cursor++ % Capacity];
                }
                else if (_end.Task.IsCompleted)
                {
                    break;
                }
                else
                {
                    _next ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = _next.Task;
                }
            }
            if (wait is not null)
            {
                await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                yield return next!;
            }
        }
        await _end.Task.ConfigureAwait(false);
    }

    // Called only by the session's watch loop. Null means the socket closed.
    internal bool Observe(SessionEvent? happened)
    {
        switch (happened?.Kind)
        {
            case "response_delta":
                if (happened.Frame.Flag("replace"))
                {
                    _step.Clear();
                }
                _step.Append(happened.Text);
                break;
            case "reasoning_delta":
                _reasoning.Append(happened.Text);
                break;
            case "responded":
                if (happened.Text.Length > 0)
                {
                    _step.Clear().Append(happened.Text);
                }
                FinishStep();
                break;
            case "blocked":
            case "interrupted":
            case null:
                FinishStep();
                break;
        }

        lock (_lock)
        {
            if (happened is { Kind: "error" })
            {
                Uri.TryCreate(happened.Frame.Text("doc_url"), UriKind.Absolute, out var docUrl);
                _end.SetException(new RouterException(0, "session events",
                    happened.Error.Length > 0 ? happened.Error : "the router reported an error")
                {
                    Type = Client.Blank(happened.Frame.Text("error_type")),
                    Code = Client.Blank(happened.Frame.Text("code")),
                    DocUrl = docUrl,
                });
                _ = _end.Task.Exception;
            }
            else
            {
                if (happened is not null)
                {
                    if (_count < Capacity)
                    {
                        _events.Add(happened);
                    }
                    else
                    {
                        _events[_count % Capacity] = happened;
                    }
                    _count++;
                }
                if (happened is null or { Kind: "blocked" or "interrupted" } or { Kind: "responded", PendingWork: false })
                {
                    _end.SetResult(happened);
                }
            }
            _next?.SetResult();
            _next = null;
            return _end.Task.IsCompleted;
        }
    }

    private void FinishStep()
    {
        if (_step.Length == 0)
        {
            return;
        }
        if (_text.Length > 0)
        {
            _text.Append('\n');
        }
        _text.Append(_step);
        _step.Clear();
    }
}
