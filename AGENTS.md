# Instructions for AI assistants working in this repository

Store Order Intake Service: decides accept/reject for each OMS order message, tracks committed
load per store and ship date, and publishes the decision. .NET 10, C#.

## Layout
- `src/Intake.Domain`: pure rules. No I/O, no packages, no clock. Everything here is unit-testable.
- `src/Intake.Service`: SQLite persistence, lane-based consumer, outbox publisher, read API.
- `tests/Intake.Tests`: xUnit. Uses the real `data/*.json` files wherever they express the case.

## Rules that must not be broken
- `sentAt` is "now" for cutoffs. Never call `DateTime.Now/UtcNow` in a decision.
- Cutoffs are store-local wall-clock times converted with `TimeZoneInfo`. Never hard-code an offset.
- A rejection lists every failing dimension. Do not return early after the first failure.
- Read load, decide, write order, write inbox row and write outbox row in ONE immediate
  transaction. Correctness must never depend on the in-process lanes.
- Committed load is derived from accepted orders. Do not add a second counter to keep in sync.
- Events leave only through the outbox. Never publish from the processor.
- Invalid messages are dead-lettered, never thrown out of the consumer and never silently dropped.

## Working style
- Prefer a small change over a new abstraction. No mediator, repository or mapper libraries.
- Warnings are errors. Every rule change needs a test that fails without it.
- If a requirement is ambiguous, record the assumption in `README.md`; do not bury it in code.

## Commands
- `dotnet test`
- `dotnet run --project src/Intake.Service`
