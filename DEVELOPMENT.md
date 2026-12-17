# Development

Read [AGENTS.md](AGENTS.md) and the `sdk-dotnet` skill
([.claude/skills/sdk-dotnet/SKILL.md](.claude/skills/sdk-dotnet/SKILL.md)) first. They give the
commands, the generated models, the tests and the release steps.

## Live tests

`LiveTests` use the customer id `examples` on the router. Set `STREAM_AGENTS_LIVE_CUSTOMER` to use
a different customer id. The tests hold real conversations, so they spend tokens.
