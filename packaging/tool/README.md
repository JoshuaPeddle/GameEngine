# Playhatch

Describe a 2D game. Your AI agent builds it, plays it and packages it.

Playhatch is a free, MIT licensed 2D game engine with an MCP server. Claude Code, Codex and any other stdio MCP client can use it to write a game, draw its art, play it without a window, look at screenshots, run its tests and build packages for desktop, browser and Android.

![Two versions of the same small arcade game: a glowing moth catches pollen under a full moon.](https://raw.githubusercontent.com/JoshuaPeddle/GameEngine/master/site/assets/moth-light.jpg)

*Made by two AI assistants from one paragraph, in about 20 and 10 minutes. [What went wrong](https://joshuapeddle.com/GameEngine/moth-light/).*

## Start

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet tool install --global playhatch
```

`playhatch --help` should now answer. If the shell cannot find it, see [the command is not found](https://joshuapeddle.com/GameEngine/agents.md#the-command-is-not-found).

**Claude Code**

```bash
claude mcp add playhatch --scope user -- playhatch mcp --projects ~/Games
```

**Codex**

```bash
codex mcp add playhatch -- playhatch mcp --projects ~/Games
```

Start a new session and describe a game. [Setup for other clients, first steps and common mistakes](https://joshuapeddle.com/GameEngine/agents/).

## What agents can and cannot do

**An agent can** make a new project, write scenes in C# and levels in JSON, draw pixel art and vector pictures, make simple sound effects, play the game with scripted input, look at screenshots, read the game's state, write and run tests, undo any change, and build packages for the desktop, the browser and Android.

**It cannot, today:**

- **Make 3D games.** The tools are for 2D only. A separate set of 3D tools is planned and does not exist yet.
- **Promise an iPhone build.** Every project has an iOS version, but no iPhone build has been proven yet.
- **Hear.** An agent can check that a sound was played, not what it sounds like.
- **Give a Mac or Linux game sound on its own.** Players need a separate library, SDL2_mixer. Without it the game runs silently.
- **Change the title or icon of the desktop window.** The app's own icon can be changed.
- **Publish.** Nothing is ever uploaded. Store accounts and signing certificates are yours to arrange.

**Not tested by anyone yet:** running the Windows packages, installing the Android packages on a phone, and running the tools on Windows.

The tools compile and run C# as the user who started them. This is not a sandbox.

## More

- [Every tool](https://joshuapeddle.com/GameEngine/tools/)
- [Write a game in C# without an agent](https://joshuapeddle.com/GameEngine/csharp/)
- [Source](https://github.com/JoshuaPeddle/GameEngine) and [issues](https://github.com/JoshuaPeddle/GameEngine/issues)

<!-- mcp-name: io.github.JoshuaPeddle/playhatch -->
