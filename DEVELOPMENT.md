# Development

Read [AGENTS.md](AGENTS.md) and the `sdk-dotnet` skill
([.claude/skills/sdk-dotnet/SKILL.md](.claude/skills/sdk-dotnet/SKILL.md)) first. They give the
commands, the generated models, the tests and the release steps.

## Live tests

`LiveTests` skip unless `STREAM_AGENTS_LIVE_URL` names a router. They use the customer id
`examples` on that router; set `STREAM_AGENTS_LIVE_CUSTOMER` to use a different one. The tests
hold real conversations, so they spend tokens.
