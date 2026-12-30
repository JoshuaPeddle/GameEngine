<!-- Generated from site/pages/readme.md. Change that file, then run: dotnet run site/build.cs -- write -->

<img src="site/assets/logo.svg" alt="" width="280">

# Playhatch

Playhatch is a free 2D game engine that AI agents can use by themselves. Describe a game to Claude Code, Codex or any other MCP client, and it creates the project, draws the art, plays the game, fixes what it finds and builds a package you can share.

[![Two versions of the same small arcade game: a glowing moth catches pollen under a full moon while a bat crosses the screen.](site/assets/moth-light.jpg)](https://joshuapeddle.com/GameEngine/moth-light/)

*The same paragraph, given to two different AI assistants. One took about 20 minutes and the other about 10, using only this engine's tools. [Read the paragraph and what went wrong](https://joshuapeddle.com/GameEngine/moth-light/).*

## Quick start

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git.

### 1. Install

The tool is **not on nuget.org yet**, so there is no install command to give you. Until there is, build it from source. This takes a few minutes and puts everything in one folder:

```bash
git clone https://github.com/JoshuaPeddle/GameEngine.git
cd GameEngine
git fetch origin pull/113/head
git checkout FETCH_HEAD
dotnet publish GameEngine.Editor.Mcp -c Release -o ~/.playhatch/mcp
```

The two `git` lines in the middle fetch [pull request 113](https://github.com/JoshuaPeddle/GameEngine/pull/113), because the agent tools are still under review and not in the main branch.

### 2. Connect your agent

**Claude Code**

```bash
claude mcp add playhatch --scope user -- dotnet ~/.playhatch/mcp/GameEngine.Editor.Mcp.dll --projects ~/Games
```

**Codex**

```bash
codex mcp add playhatch -- dotnet ~/.playhatch/mcp/GameEngine.Editor.Mcp.dll --projects ~/Games
```

Any other client that starts a stdio server works too: [setup for each client](https://joshuapeddle.com/GameEngine/agents/).

### 3. Type an idea

Start a new session and ask:

> Use the playhatch tools. Run doctor first. Then make a game where I am a lighthouse keeper turning a beam of light to guide boats past rocks. It gets busier over time. Play it yourself, fix what is not fun, and build a desktop package.

The game appears in `~/Games`. It is an ordinary C# project that you own and can open, change and put in git.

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

**Anyone who can call the tools can run code as you.** They compile and run C#, like an agent with a shell. Files outside your games folder are refused when an agent asks for them, but this is not a sandbox. [How that works](https://joshuapeddle.com/GameEngine/agents/#what-it-may-touch).

## If you write C# yourself

A game is a normal .NET project: scenes in C#, levels in JSON, tests that run without a window. The engine has no UI framework in it and advances one frame at a time when you call `Engine.Tick`, so you can embed it.

- [Start in C#](https://joshuapeddle.com/GameEngine/csharp/)
- [Engine reference](docs/engine-reference.md): components, input, assets, level files, embedding
- [Scripting guide](docs/16-scripting.md) and [compiler warnings](docs/20-analyzer.md)
- [Sample games](https://joshuapeddle.com/GameEngine/demos/), and one to [play in the browser](https://joshuapeddle.com/GameEngine/play/)

## Links

- **For agents:** [llms.txt](https://joshuapeddle.com/GameEngine/llms.txt), [agent guide](https://joshuapeddle.com/GameEngine/agents.md), [every tool](https://joshuapeddle.com/GameEngine/tools.md)
- [How it compares with other engines](https://joshuapeddle.com/GameEngine/compare/)
- [Report a problem](https://github.com/JoshuaPeddle/GameEngine/issues)
- Changing the engine itself: [AGENTS.md](AGENTS.md) and [docs](docs/README.md)

## Licence

The engine is [MIT licensed](LICENSE). Games you make with it are yours. Notices for other people's code are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The demo art and sounds are [CC0](GameEngine.Demo/assets/LICENSE).
