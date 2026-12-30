# Copilot instructions

This repository's instructions for coding agents are in `AGENTS.md` at the root, and in the
AGENTS.md files of the folders listed under "Scoped guidance" there. They are the source: read them
before changing code, and when they and this file disagree, they win. This file repeats only what
every Copilot feature must see, including the ones that do not read AGENTS.md.

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

## Rules that always apply

<!--#if (UseExample) -->
- Follow the closest existing code (`src/MyProject.Server/Rooms/Dots` is the sample room game)
<!--#else -->
- Follow the closest existing code (`src/MyProject.Server/Rooms/IRoomGame.cs` says what a room game does)
<!--#endif -->
  instead of adding new patterns or abstractions.
- A room's members and state are touched only by the room's own loop: post a `RoomWork` to it,
  never call into it or add locks. Nothing on a receive loop waits on another client.
- Check every value a client sends; errors are `ErrorMessage` with a code from `ErrorCodes`.
- Use the injected `TimeProvider`, never `DateTime.Now` or `DateTime.UtcNow`.
- Never log resume tokens, chat text or whole messages. No secrets in appsettings files.
- Add package versions to `Directory.Packages.props` only, and no packages that need a commercial
  licence.
- Never skip or weaken a test to get a green build.

Recipes for common changes are in `.ai/workflows/`; task handoffs are in `.ai/tasks/`.
