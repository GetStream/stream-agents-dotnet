// A text agent that replies to your questions in the terminal.
//
// Type a question. Then press Enter. Jean replies in text, and uses get_weather when you
// ask about the weather. Press Ctrl-D to quit.
//
// Jean does not join a call, so the program needs no Stream API key when it uses a local
// router.
//
//   STREAM_ACCELERATION_URL=http://localhost:8080 \
//   STREAM_ACCELERATION_CUSTOMER_ID=acme \
//   dotnet run --project examples/text
//
// When the program runs SyncAsync, the SDK reads the agent from examples/text/agents/jean.
// Text.csproj sets examples/text as the working directory of dotnet run, so you can run the
// command from any directory.

using System.ComponentModel;
using GetStream.Agents;

await using var agent = new Agent(new AgentOptions
{
    // Config is the name of the agent. The SDK reads the agent from the directory
    // agents/jean. Use Pipeline to select the LLM for each conversation of this agent.
    Config = "jean",
    Instructions = "You are Jean, a friendly assistant. Keep answers to a sentence or two.",
    Pipeline = new Pipeline { Llm = "llm-fast" },
    // Stream adds the label customer_id=123 to the cost of each request. Jean recalls only
    // the memories of the user 123.
    CostTracking = new Dictionary<string, string> { ["customer_id"] = "123" },
    MemoryFilter = new Dictionary<string, string> { ["user_id"] = "123" },
});

// Upload agents/jean to Stream. Jean then uses the tool group from agents/jean in this
// conversation. If the files did not change after the last sync, the SDK does not upload
// them again. This applies only when no other sync changed the agent on Stream.
await agent.SyncAsync();

// Register get_weather so that the LLM can use it. The tool runs in this process. Stream
// accepts only a tool that is in a tool group. In agent.yaml, the tool group weather
// contains get_weather.
agent.Tools.Register<GetWeatherArguments, string>("get_weather", "Get the current weather for a location",
    (arguments, _) => Task.FromResult($"It is 20 degrees and sunny in {arguments.Location}."));

// Start a text conversation. Jean does not join a call. At the end of the program,
// await using closes the conversation.
await using var session = await agent.ChatAsync();

// Read one question from each line until you press Ctrl-D. Skip the empty lines.
Console.WriteLine("Ask Jean something. Press Ctrl-D to quit.");
while (Console.ReadLine() is { } line)
{
    var question = line.Trim();
    if (question == "")
    {
        continue;
    }
    // Send the question to Jean. Then print each part of the response when it arrives.
    var response = await session.Responses.CreateAsync(question);
    await foreach (var part in response.TextStreamAsync())
    {
        Console.Write(part);
    }
    Console.WriteLine();
}

// The LLM sets the value of Location when it uses get_weather.
record GetWeatherArguments([Description("The city and state, for example Boulder, CO.")] string Location);
