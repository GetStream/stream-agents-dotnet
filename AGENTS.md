# AGENTS.md

The .NET SDK for Stream's agents backend, NuGet package `stream-agents`, namespace
`GetStream.Agents`. The router and its API live in
[GetStream/Agents](https://github.com/GetStream/Agents).

Before you change the SDK, read the `sdk-dotnet` skill (`.claude/skills/sdk-dotnet/SKILL.md`):
the toolchain, naming, the generator, dependencies, sockets, dispatch and tests.

## .NET

Nothing is installed on the host. Every command runs in Docker, from the repository root:

```bash
D="docker run --rm -v $PWD:/repo -v va-nuget:/root/.nuget -w /repo mcr.microsoft.com/dotnet/sdk:10.0"
$D dotnet test --project tests/GetStream.Agents.Tests
$D dotnet format --verify-no-changes
$D dotnet run --project tools/Generate   # after a change to tools/Generate
$D scripts/update-spec accelerate-vX.Y.Z   # take a new spec
```

## The spec

`api/openapi.yaml` is a copy of `acceleration/api/openapi.yaml` in GetStream/Agents. Never edit
it by hand, and never edit `src/GetStream.Agents/Generated/Models.cs`. Run
`scripts/update-spec <tag>` with a router tag (`accelerate-vX.Y.Z`). The script writes
`api/openapi.yaml` and `.spec-version` (the tag and its commit). It then regenerates
`src/GetStream.Agents/Generated/Models.cs`. Commit these three files.

## Testing

- Never mock. The tests run against `TestRouter`, a real Kestrel server (see the `sdk-dotnet`
  skill).
- Test behavior, not calling a path. Assert on outputs and state.
- Every new test catches a defect you can name. If a plausible broken implementation still
  passes, fix the test or drop it.
- A regression test fails before the fix; if you could not check that, say why.
- Never weaken or delete a meaningful test to get green.
- Wait for async state with a deadline, not a sleep.

## Code style

- Smallest possible diff. Prefer deleting code over adding it.
- Match the style and abstraction level of surrounding code.
- Fix root causes, not symptoms.
- Background work, queues, retries and caches need an owner, a bound and a shutdown.
- Never invent results or say a check passed that you did not run.
