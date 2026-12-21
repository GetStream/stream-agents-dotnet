// A voice agent that talks with you on a Stream call in your browser.
//
// Jean joins a new call. The program prints a link to the call. Open the link. Then talk to
// Jean. Ask about the weather to see Jean use get_weather. Press Ctrl-C to stop.
//
// Stream runs speech-to-text, the LLM and text-to-speech. Only the tool runs in this
// process. The program prints the conversation to stdout. These lines contain the speech of
// the caller as plain text. Remove them from any output that you store.
//
//   STREAM_ACCELERATION_URL=http://localhost:8080 \
//   STREAM_ACCELERATION_CUSTOMER_ID=acme \
//   STREAM_API_KEY=... STREAM_API_SECRET=... \
//   dotnet run --project examples/voice
//
// When the program runs SyncAsync, the SDK reads the agent from examples/voice/agents/jean.
// Voice.csproj sets examples/voice as the working directory of dotnet run, so you can run
// the command from any directory. Set EXAMPLE_BASE_URL to open the link on a different
// deployment of the demo page.

using System.ComponentModel;
using GetStream.Agents;

// When you press Ctrl-C, the program stops. Jean leaves the call, and the program closes
// the session.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

await using var agent = new Agent(new AgentOptions
{
    // Config is the name of the agent. The SDK reads the agent from the directory
    // agents/jean.
    Config = "jean",
    Instructions = "You are Jean, a voice assistant. Be brief and warm, and answer in one or two sentences.",
    // Stream runs the speech-to-text model, the LLM and the text-to-speech model. When Jean
    // joins the call, Jean says the greeting exactly as it is written here. The LLM does
    // not change the greeting.
    Pipeline = new Pipeline
    {
        Stt = "deepgram/flux-general-en",
        Tts = "cartesia/sonic-preview",
        Llm = "gemini/gemini-3.8-flash",
        Greeting = "Hey, I'm Jean. What can I do for you?",
    },
    // On a call, Jean can send a difficult question to a skill. A subagent runs the skill.
    // The subagent is a second, slower model. At the same time, Jean continues to talk to
    // the caller. When the skill ends, Jean replies with the result of the skill. Each agent
    // has three built-in skills: think, recall and explain.
    //
    // Harness selects the subagent. To use your own skills, add a Markdown file for each
    // skill to agents/jean/skills/. Your skills replace the built-in skills.
    Harness = new Harness
    {
        Subagents = new Dictionary<string, string> { ["default"] = "openai/gpt-5.6-sol" },
    },
});

// Upload agents/jean to Stream. Jean then uses the tool group from agents/jean and the
// subagent from Harness on this call. If the files and the options did not change after
// the last sync, the SDK does not upload the agent again. This applies only when no other
// sync changed the agent on Stream.
await agent.SyncAsync(cancellation.Token);

// Register get_weather so that the LLM can use it. The tool runs in this process. Stream
// accepts only a tool that is in a tool group. In agent.yaml, the tool group weather
// contains get_weather.
agent.Tools.Register<GetWeatherArguments, string>("get_weather", "Get the current weather for a location",
    (arguments, _) => Task.FromResult($"It is 20 degrees and sunny in {arguments.Location}."));

// Start a voice session. Stream creates a new call for the session, and Jean joins the
// call. JoinAsync returns when Jean is on the call.
Console.WriteLine("Jean joins a new Stream call.");
await using var session = await agent.JoinAsync(cancellationToken: cancellation.Token);

// The link contains a user token. Do not write the link to logs.
Console.WriteLine();
Console.WriteLine("  Open this link to talk to Jean:");
Console.WriteLine($"  {agent.MonitorUrl(session)}");
Console.WriteLine();

// Print a line when a participant joins the call or when the caller speaks. Print a line
// when Jean replies or uses a tool. Print each error to stderr. The loop ends when the
// session ends or when you press Ctrl-C.
try
{
    await foreach (var sessionEvent in session.EventsAsync(cancellation.Token))
    {
        switch (sessionEvent)
        {
            case { Kind: "participant_joined", Participant: { } participant }:
                Console.WriteLine($"{(participant.Name != "" ? participant.Name : participant.UserId)} is on the call");
                break;
            case { Kind: "heard" }:
                Console.WriteLine($"caller: {sessionEvent.Text}");
                break;
            case { Kind: "responded", Text: not "" }:
                Console.WriteLine($"jean:   {sessionEvent.Text}");
                break;
            case { Kind: "tool_ran" }:
                Console.WriteLine($"        (used {sessionEvent.Frame.Text("tool")})");
                break;
            case { Kind: "error" }:
                Console.Error.WriteLine($"error: {sessionEvent.Error}");
                break;
        }
    }
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
}
Console.WriteLine("The call ended.");

// The LLM sets the value of Location when it uses get_weather.
record GetWeatherArguments([Description("The city and state, for example Boulder, CO.")] string Location);
