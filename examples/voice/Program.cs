// A voice agent on a Stream call.
//
// The whole pipeline runs in the acceleration backend. The pipeline joins the call,
// transcribes speech, answers and speaks. Only the get_weather function and the definition
// of the agent run here.
//
//   STREAM_ACCELERATION_URL=http://localhost:8080 \
//   STREAM_ACCELERATION_CUSTOMER_ID=acme \
//   STREAM_API_KEY=... STREAM_API_SECRET=... \
//   dotnet run --project examples/voice
//
// The program joins a Stream call and prints a link. A person can open the link in a
// browser to talk to the agent. This needs no telephony.
//
// The program prints the words of the caller and of the agent to stdout. You can follow
// the call from a terminal. These lines contain the caller's speech as plain text. Remove
// them from any output that you store.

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
    // Flash-Lite makes the conversation fast. It is not suitable for arithmetic or
    // multi-step questions. A subagent turns on the built-in think, recall and explain
    // skills. Jean sends hard questions to Sol and continues to talk while Sol reasons.
    // The harness is part of the stored config. SyncAsync writes the stored config, and
    // the session starts with it.
    Harness = new Harness
    {
        Subagents = new Dictionary<string, string> { ["default"] = "openai/gpt-5.6-sol" },
    },
});
await agent.SyncAsync(stop.Token);
agent.Tools.Register<GetWeather, string>("get_weather", "Get the current weather for a location",
    (weather, _) => Task.FromResult($"It is 20 degrees and sunny in {weather.Location}."));

Console.WriteLine("The agent joins a Stream call.");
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
                // This prints the words of the caller to stdout.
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

// GetWeather is Jean's only tool. The model sets the value of its property.
record GetWeather([Description("the city and state, e.g. Boulder, CO")] string Location);
