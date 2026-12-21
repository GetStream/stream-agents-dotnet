// A voice agent on a Stream call.
//
// The whole pipeline runs in the acceleration backend: it joins the call, transcribes,
// answers and speaks. What runs here is the get_weather function and the deciding of what
// the agent is.
//
//   STREAM_ACCELERATION_URL=http://localhost:8080 \
//   STREAM_ACCELERATION_CUSTOMER_ID=acme \
//   STREAM_API_KEY=... STREAM_API_SECRET=... \
//   dotnet run --project examples/voice
//
// It joins a Stream call and prints a link a person can open to talk to the agent from a
// browser, which needs no telephony.
//
// It prints what the caller and the agent say to stdout, so you can follow the call from a
// terminal. That is the caller's speech in plain text: take those lines out of anything
// whose output is kept.

using System.ComponentModel;
using GetStream.Agents;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

await using var agent = new Agent(new AgentOptions
{
    Config = "jean",
    Instructions = "You are Jean, a voice assistant. Be brief and warm, and answer in one or two sentences.",
    Pipeline = new Pipeline
    {
        Stt = "deepgram/flux-general-en",
        Tts = "cartesia/sonic-preview",
        Llm = "gemini/gemini-3.8-flash",
        Greeting = "Hey, I'm Jean. What can I do for you?",
    },
    // Flash-Lite keeps the conversation quick but is not the model to work an
    // arithmetic or multi-step question out on. A subagent is what turns the
    // built-in think, recall and explain skills on: Jean hands the hard ones to Sol
    // and keeps talking while it reasons. The harness is part of the stored config,
    // which SyncAsync writes and the session starts from.
    Harness = new Harness
    {
        Subagents = new Dictionary<string, string> { ["default"] = "openai/gpt-5.6-sol" },
    },
});
await agent.SyncAsync(stop.Token);
agent.Tools.Register<GetWeather, string>("get_weather", "Get the current weather for a location",
    (weather, _) => Task.FromResult($"It is 20 degrees and sunny in {weather.Location}."));

Console.WriteLine("joining a Stream call");
await using var session = await agent.JoinAsync(cancellationToken: stop.Token);

Console.WriteLine();
Console.WriteLine("  Open this to talk to Jean:");
Console.WriteLine($"  {agent.MonitorUrl(session)}");
Console.WriteLine();

try
{
    await foreach (var happened in session.EventsAsync(stop.Token))
    {
        switch (happened)
        {
            case { Kind: "participant_joined", Participant: { } participant }:
                Console.WriteLine($"{(participant.Name != "" ? participant.Name : participant.UserId)} is on the call");
                break;
            case { Kind: "heard" }:
                // The caller's own words, on stdout.
                Console.WriteLine($"caller: {happened.Text}");
                break;
            case { Kind: "responded", Text: not "" }:
                Console.WriteLine($"jean:   {happened.Text}");
                break;
            case { Kind: "tool_ran" }:
                Console.WriteLine($"        (ran {happened.Frame.Text("tool")})");
                break;
            case { Kind: "error" }:
                Console.Error.WriteLine($"error: {happened.Error}");
                break;
        }
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
}
Console.WriteLine("the call ended");

// GetWeather is the one tool Jean has. Its property is what the model fills in.
record GetWeather([Description("the city and state, e.g. Boulder, CO")] string Location);
