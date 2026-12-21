# Stream Agents .NET SDK

<p align="center">
  <a href="https://github.com/GetStream/stream-agents-dotnet/actions/workflows/ci.yml"><img src="https://github.com/GetStream/stream-agents-dotnet/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://www.nuget.org/packages/stream-agents"><img src="https://img.shields.io/nuget/v/stream-agents" alt="NuGet" /></a>
  <a href="https://dotnet.microsoft.com/en-us/download/dotnet/10.0"><img src="https://img.shields.io/badge/.NET-10%2B-512BD4" alt=".NET 10+" /></a>
</p>

The .NET SDK for [Stream Agents](https://github.com/GetStream/Agents), an open source framework
for text and voice agents.

* **Build quickly.** Build agents for support, legal, healthcare and other domains. Give your
  coding agent the Stream skills from [getstream.io/SKILL.md](https://getstream.io/SKILL.md).
* **Sovereign AI.** You are not locked in to one model, database or memory provider. Change
  to a better model when it is released, to a cheaper open model, or to your own model.
* **Performance and edge.** The backend is written in Go. The hosted version runs on an edge
  network around the world and uses WARP for fast audio.

## Quick Links

- [Quickstart](https://getstream.io/agents/docs/quickstart/?server=dotnet-csharp): build an agent
  and connect an app to it
- [Documentation](https://getstream.io/agents/docs/?server=dotnet-csharp): agents, sessions,
  tools, connectors and auth
- [Tool calling and dispatch](https://getstream.io/agents/docs/tool-calling-and-dispatch/?server=dotnet-csharp)
- [.NET SDK guide](https://getstream.io/agents/docs/dotnet/?server=dotnet-csharp)
- [getstream.io/SKILL.md](https://getstream.io/SKILL.md): skills that teach Claude Code, Cursor
  or Codex to build with Stream
- [MCP server](https://getstream.io/cli/docs/mcp/): gives your coding agent access to your Stream
  apps

## Installation

```bash
dotnet add package stream-agents
```

## Requirements

- .NET 10 or later
- The API key and secret of a Stream app

## Quickstart

### 1. Set the credentials

Export the API key and secret of your Stream app:

```bash
export STREAM_API_KEY=your_api_key
export STREAM_API_SECRET=your_api_secret
```

### 2. Create an agent and open a session

Create the directory `agents/myagent` with an `agent.yaml` file:

```yaml
name: myagent
description: A support agent that answers questions about orders.
```

Put the system prompt in `agents/myagent/instructions.md`. Then create the agent, sync it and open
a session:

```csharp
using GetStream.Agents;

await using var agent = new Agent(new AgentOptions { Config = "myagent" });
await agent.SyncAsync();

await using var session = await agent.ChatAsync();
```

`new Agent` loads the agent from `agents/myagent`. `SyncAsync` uploads that directory to Stream,
and new sessions use it.

### 3. Send a message

Ask the agent a question and print the reply as it arrives:

```csharp
var response = await session.Responses.CreateAsync("Where is order 1042?");
await foreach (var text in response.TextStreamAsync())
{
    Console.Write(text);
}
Console.WriteLine();
```

The stream ends with the final reply, after the agent runs its tools.

### 4. Add a tool

A tool is a C# function that you register on the agent with `Tools.Register`. The properties of a
record describe the tool's arguments, and a `[Description]` attribute tells the model what each
argument is. Put this code before `ChatAsync` from step 2:

```csharp
agent.Tools.Register<LookupOrder, string>("lookup_order", "Look up an order by its number",
    (order, cancellationToken) => Task.FromResult($"Order {order.OrderId} shipped yesterday."));
```

Put the record at the end of the file, and add `using System.ComponentModel;` at the top:

```csharp
record LookupOrder([Description("The order number, for example 1042")] string OrderId);
```

Then add the tool to a tool group in `agent.yaml`:

```yaml
tools:
  - name: orders
    tools: [lookup_order]
```

When the model calls `lookup_order`, the SDK runs your function and sends the result back to the
model. The function runs in your service, so a tool can read your database or call your internal
APIs. If no tool group contains the tool, `ChatAsync` fails with a `RouterException` with 400
`tool_not_configured`. See
[Tool calling and dispatch](https://getstream.io/agents/docs/tool-calling-and-dispatch/?server=dotnet-csharp).

### 5. Call the agent

`JoinAsync` starts a voice session, and the agent joins a Stream call. Open the link from
`MonitorUrl` in a browser to talk to the agent:

```csharp
await using var voice = await agent.JoinAsync();
Console.WriteLine(agent.MonitorUrl(voice));
await voice.WaitAsync();
```

`WaitAsync` returns when the conversation ends.

### 6. Create a user token

Client SDKs connect to Stream as a user, with a user token. Create the token on your backend: the
app's secret signs it, and the secret must not reach the device.

```csharp
using var api = new Client();
var token = api.CreateUserToken("user-42");
Console.WriteLine(token);
```

## More Examples

- [text](https://github.com/GetStream/stream-agents-dotnet/tree/main/examples/text): a text
  agent that replies to your questions in the terminal.
- [voice](https://github.com/GetStream/stream-agents-dotnet/tree/main/examples/voice): a voice
  agent that talks with you on a Stream call in your browser.

## What else is in the box

- **Agents as code.** Keep the agent's config, instructions, skills, knowledge and simulations in
  a directory next to your code. Review changes in pull requests, and ship them with `SyncAsync`.
  See [Creating an agent](https://getstream.io/agents/docs/creating-an-agent/?server=dotnet-csharp).
- **Dispatch workers.** Answer the chats and phone calls that users start, from a worker on your
  own servers. The worker connects out to Stream, so you open no ports. See
  [Tool calling and dispatch](https://getstream.io/agents/docs/tool-calling-and-dispatch/?server=dotnet-csharp).
- **Conversation history.** Users come back to their conversations: list, search and resume
  them. Fork a conversation to try it again with a different model or agent. See
  [Session history and forking](https://getstream.io/agents/docs/session-history-and-forking/?server=dotnet-csharp).
- **Telephony.** Let the agent answer calls to your phone numbers, and place calls from code. See
  [Telephony](https://getstream.io/agents/docs/telephony/?server=dotnet-csharp).
- **Model routing.** One API for LLMs, speech to text, text to speech and search. A route tries
  its preferred model first and fails over to the next one when it is down. Change the model in
  the config, not in the code. See
  [Routers](https://getstream.io/agents/docs/router-intro/?server=dotnet-csharp).
- **Spend limits.** Cap what the organization, an app, an API key, a user or a team can spend in
  a day, a week or a month. See
  [Spend limits](https://getstream.io/agents/docs/spend-limits/?server=dotnet-csharp).
- **Per-user connections.** Let each user connect their own Linear account from your app: your
  backend starts the OAuth sign-in, and the agent then acts as that user. Connect the company's
  account once for all users. See
  [User connection](https://getstream.io/agents/docs/connectors/user-connection/?server=dotnet-csharp).

## Development

See [DEVELOPMENT.md](https://github.com/GetStream/stream-agents-dotnet/blob/main/DEVELOPMENT.md)
to build and test the SDK.

## License

Apache 2.0. See [LICENSE](https://github.com/GetStream/stream-agents-dotnet/blob/main/LICENSE).
