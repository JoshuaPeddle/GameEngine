<!-- Generated from site/pages/readme.md. Change that file, then run: dotnet run site/build.cs -- write -->

<img src="site/assets/icon.svg" alt="" width="72">

# GameEngine

**Tell an AI assistant what game you want, and it makes the game for you.** GameEngine gives the assistant what it needs to make small 2D games: it draws the pictures, writes the rules, plays the game to find what is wrong, and packs it so you can share it. GameEngine is free and open source.

[![Two versions of the same small arcade game: a glowing moth catches pollen under a full moon while a bat crosses the screen.](site/assets/moth-light.jpg)](https://joshuapeddle.com/GameEngine/moth-light/)

*Two different AI assistants got the same request. These are their games, made in 19 and 10 minutes. [What they were asked, and what went wrong](https://joshuapeddle.com/GameEngine/moth-light/).*

## What you need

- **A computer** with macOS or Linux. Windows is meant to work, and nobody has tried it. A phone or tablet can show this page but cannot make the games.
- **An AI assistant on that computer that can use tools**, such as Claude Code or Codex. It connects to GameEngine through MCP, a common way to give assistants tools. What the assistant costs is between you and its maker.
- **Some patience.** Setting up takes a few minutes and about 2 GB of space. A small game took two assistants 10 and 19 minutes.

You do not need to know how to program.

## Start

### 1. Ask your assistant to set it up

Open the assistant on your computer and give it this:

> Read https://joshuapeddle.com/GameEngine/agents.md and set up GameEngine for me. Tell me before you install anything.

GameEngine is new and has no installer yet, so your assistant puts it together from the source code. It needs the free [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git, and will tell you if one is missing.

### 2. Describe your game

Start a new conversation with the assistant, so that it sees its new tools, and say what you want. For example:

> Use the gameengine tools to make me a game. I am a lighthouse keeper turning a beam of light to guide boats past rocks, and it gets busier over time. Play it yourself, fix what is not fun, and build a desktop package.

### 3. Play it, and ask for changes

The assistant tells you where the game is. Play it, then say what to change: "the boats are too fast", "make the sea darker".

Prefer to do it by hand? [The steps are below](#set-it-up-by-hand).

## What it can and cannot do

**An agent can** make a new project, write scenes in C# and levels in JSON, draw pixel art and vector pictures, make simple sound effects, play the game with scripted input, look at screenshots, read the game's state, write and run tests, undo any change, and build packages for the desktop, the browser and Android.

**It cannot, today:**

- **Make 3D games.** The tools are for 2D only. A separate set of 3D tools is planned and does not exist yet.
- **Promise an iPhone build.** Every project has an iOS version, but no iPhone build has been proven yet.
- **Hear.** An agent can check that a sound was played, not what it sounds like.
- **Give a Mac or Linux game sound on its own.** Players need a separate library, SDL2_mixer. Without it the game runs silently.
- **Change the title or icon of the desktop window.** The app's own icon can be changed.
- **Publish.** Nothing is ever uploaded. Store accounts and signing certificates are yours to arrange.

**Not tested by anyone yet:** running the Windows packages, installing the Android packages on a phone, and running the tools on Windows.

**Anyone who can call the tools can run code as you.** They compile and run C#, like an assistant with a command line. Files outside your games folder are refused when an assistant asks for them, but this is not a sandbox. [How that works](https://joshuapeddle.com/GameEngine/agents/#what-it-may-touch).

**Your games are yours**, to share or to sell. A finished game contains this engine and other people's free code, and their licences ask you to pass their texts on with it, in the package or on a screen in the game. These are [the engine's licence](https://github.com/JoshuaPeddle/GameEngine/blob/master/LICENSE) and the ones named in [the list of notices](https://github.com/JoshuaPeddle/GameEngine/blob/master/THIRD-PARTY-NOTICES.md). The tools do not add them for you yet.

## Set it up by hand

This is for people who are at home on a command line. You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git.

**Install**

The tool is **not on nuget.org yet**, so there is no install command to give you. Until there is, build it from source. This takes a few minutes and puts everything in one folder:

```bash
git clone https://github.com/JoshuaPeddle/GameEngine.git
cd GameEngine
git fetch origin pull/113/head
git checkout FETCH_HEAD
dotnet publish GameEngine.Editor.Mcp -c Release -o ~/.gameengine/mcp
```

The two `git` lines in the middle fetch [pull request 113](https://github.com/JoshuaPeddle/GameEngine/pull/113), because the agent tools are still under review and not in the main branch.

**Connect Claude Code or Codex**

**Claude Code**

```bash
claude mcp add gameengine --scope user -- dotnet ~/.gameengine/mcp/GameEngine.Editor.Mcp.dll --projects ~/Games
```

**Codex**

```bash
codex mcp add gameengine -- dotnet ~/.gameengine/mcp/GameEngine.Editor.Mcp.dll --projects ~/Games
```

Any other client that starts a stdio MCP server works too: [setup for each client](https://joshuapeddle.com/GameEngine/agents/). Then start a new session and ask it to run `doctor`, which checks what your computer can do.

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

[MIT](LICENSE). Notices for other people's code are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The demo art and sounds are [CC0](GameEngine.Demo/assets/LICENSE).
