// A text-only conversation.
//
// Nothing is transcribed and nothing is spoken, so no call is joined and no Stream
// credentials are needed. Everything between hearing a question and answering it is
// unchanged: the same instructions, the same skills and the same functions a call
// would have had.
//
//   STREAM_ACCELERATION_URL=http://localhost:8080 \
//   STREAM_ACCELERATION_CUSTOMER_ID=acme \
//   dotnet run --project examples/text

using System.ComponentModel;
using GetStream.Agents;

await using var agent = new Agent(new AgentOptions
{
    Config = "jean",
    Instructions = "You are Jean, a friendly assistant. Keep answers to a sentence or two.",
    Pipeline = new Pipeline { Llm = "llm-fast" },
    CostTracking = new Dictionary<string, string> { ["customer_id"] = "123" },
    MemoryFilter = new Dictionary<string, string> { ["user_id"] = "123" },
});
await agent.SyncAsync();
agent.Tools.Register<GetWeather, string>("get_weather", "Get the current weather for a location",
    (weather, _) => Task.FromResult($"It is 20 degrees and sunny in {weather.Location}."));

await using var session = await agent.ChatAsync();

Console.WriteLine("Ask Jean something. Ctrl-D to leave.");
while (Console.ReadLine() is { } line)
{
    var question = line.Trim();
    if (question == "")
    {
        continue;
    }
    var response = await session.Responses.CreateAsync(question);
    await foreach (var text in response.TextStreamAsync())
    {
        Console.Write(text);
    }
    Console.WriteLine();
}

// GetWeather is the one tool Jean has. Its property is what the model fills in.
record GetWeather([Description("the city and state, e.g. Boulder, CO")] string Location);
