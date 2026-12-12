# NosGM TestKit (phase 1)

A standalone .NET 10 executable for repeatable, offline regression scenarios.
It compiles the existing production ticket store, permit store and parser
sources directly. No changes to the legacy solution, runtime routing, SQL
Server, SCS, gRPC, or client protocol are required. No third-party package or
game asset is introduced.

## Run

From the repository root, with the stable SDK specified in global.json:

    dotnet run --project tests/NosGM.TestKit/NosGM.TestKit.csproj -c Release

The same scenario runs twice, with singleton stores cleared between runs.
Both must match the committed semantic transcript. A failed assertion or
transcript mismatch exits nonzero. Synthetic account and token values are
never written to the transcript. The scenario uses the production wall clock
and a generous two-minute lease, not a virtual clock; expiry timing is not
tested here.

## What is covered

- Stable session ID across five modern ticket entries.
- One-use World permits, duplicate issue and invalid session rejection.
- Fresh permits for reselection, revoke/reissue and IP binding.
- 32 competing consume requests: exactly one can succeed.
- Cleanup of outstanding permits.

These are component-level scenarios of the legacy store implementation,
not end-to-end character reselection, socket reconnect, gRPC/SCS parity,
or production-capacity claims. They run in an isolated process; never
clear singleton stores in a running game server.

## Reuse existing checks

The GitHub Actions workflow also runs the existing load generator self-test
via scripts/run-load-test-local.ps1 -SelfTest. It does not start or target
a game server. Existing fixtures under tests/fixtures, authentication and
cluster self-tests, and production assembly verification scripts remain
unchanged. The existing verification ladder and real-client acceptance
remain required for release.

## Architecture reference

Inspired by NosVibeEMU's documented simulator/golden-transcript approach:
https://github.com/NosVibeCommunity/NosVibeEMU/blob/dev/docs/spec/toolkit/scenarios.md

This is an original C# scenario implementation using NosGM's existing
production code; no upstream Rust code or proprietary data is copied.
Follow docs/LICENSING.md and docs/PROVENANCE.md for any future adaptations.

## Next steps

1. Add production-assembly and gRPC parity scenarios, then a real-client
   character reselection/disconnect scenario.
2. Reuse existing region/channel and login fixtures; add movement and
   map-transition coverage.
3. Reuse Tools/NosGM.LoadTest for controlled 250-player World/gameplay
   acceptance on authorized infrastructure with test accounts.
4. Record latency, allocations, queue depth and resource consumption
   before proposing performance budgets. Do not substitute TCP-only
   capacity for playable-character capacity.
