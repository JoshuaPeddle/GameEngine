<!-- Generated from site/pages/readme.md. Change that file, then run: dotnet run site/build.cs -- write -->

<img src="site/assets/icon.svg" alt="" width="72">

# Unscripted

**Tell an AI assistant what game you want, and it makes the game for you.** Unscripted gives the assistant what it needs to make small 2D games: it draws the pictures, writes the rules, plays the game to find what is wrong, and packs it so you can share it. Unscripted is free and open source.

[![Two versions of the same small arcade game: a glowing moth catches pollen under a full moon while a bat crosses the screen.](site/assets/moth-light.jpg)](docs/moth-light.md)

*Two different AI assistants got the same request. These are their games, made in 19 and 10 minutes. [What they were asked, and what went wrong](docs/moth-light.md).*

## What you need

- **A computer** with macOS or Linux. Windows is meant to work, and nobody has tried it. A phone or tablet can show this page but cannot make the games.
- **An AI assistant on that computer that can use tools**, such as Claude Code or Codex. It connects to Unscripted through MCP, a common way to give assistants tools. What the assistant costs is between you and its maker.
- **Some patience.** Setting up takes a few minutes and about 2 GB of space. A small game took two assistants 10 and 19 minutes.

You do not need to know how to program.

## Start

### 1. Ask your assistant to set it up

Open the assistant on your computer and give it this:

> Read https://raw.githubusercontent.com/JoshuaPeddle/UnscriptedEngine/master/docs/agent-guide.md and set up Unscripted for me. Tell me before you install anything.

Unscripted is new and has no installer yet, so your assistant puts it together from the source code. It needs the free [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git, and will tell you if one is missing.

### 2. Describe your game

Start a new conversation with the assistant, so that it sees its new tools, and say what you want. For example:

> Use the unscripted tools to make me a game. I am a lighthouse keeper turning a beam of light to guide boats past rocks, and it gets busier over time. Play it yourself, fix what is not fun, and build a desktop package.

### 3. Play it, and ask for changes

The assistant tells you where the game is. Play it, then say what to change: "the boats are too fast", "make the sea darker".

Prefer to do it by hand? [The steps are below](#set-it-up-by-hand).

## What it can and cannot do

**An agent can** make a new project, write scenes in C# and levels in JSON, draw pixel art and vector pictures, make simple sound effects, play the game with scripted input, look at screenshots, read the game's state, write and run tests, undo any change, and build packages for the desktop, the browser and Android.

**It cannot, today:**

- **Make 3D games.** The tools are for 2D only. A separate set of 3D tools is planned and does not exist yet.
- **Promise an iPhone build.** Every project has an iOS version, but no iPhone build has been proven yet.
- **Hear.** New games play sound on every platform. An agent can check that a sound was played, not what it sounds like, so listen to it yourself.
- **Publish.** Nothing is ever uploaded. Store accounts and signing certificates are yours to arrange.

**Not tested by anyone yet:** listening to the sound of a finished package, running the Windows packages, installing the Android packages on a phone, and running the tools on Windows.

**Anyone who can call the tools can run code as you.** They compile and run C#, like an assistant with a command line. Files outside your games folder are refused when an assistant asks for them, but this is not a sandbox. [How that works](docs/agent-guide.md#what-it-may-touch).

**Your games are yours**, to share or to sell. A finished game contains this engine and other people's free code, and their licences ask you to pass their texts on with it. Packages for the desktop and the browser already carry them. For a phone, the tools put them beside the package, and showing them on a screen in the game is up to you. [What is in there](https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/THIRD-PARTY-NOTICES.md).

## Set it up by hand

This is for people who are at home on a command line. You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git.

### Install

The tool is **not on nuget.org yet**. Until it is, build it from source. This takes a few minutes. First get the source, then build the tool. The last line installs the package you just made, from that folder and from nowhere else:

```bash
git clone https://github.com/JoshuaPeddle/UnscriptedEngine.git
cd UnscriptedEngine
```

```bash
dotnet run site/build.cs -- records 0.1.0-trial
dotnet pack GameEngine.Editor.Mcp -c Release -p:Version=0.1.0-trial -o ~/.unscripted/feed
dotnet tool install --global UnscriptedEngine --version 0.1.0-trial --source ~/.unscripted/feed
```

To build a newer one later, use a new version number, such as `0.1.1-trial`, in all three places, and `dotnet tool update` in the last line. NuGet keeps what it has seen: with the old number, new games would get the old engine.

`unscripted --help` should now answer. If the shell cannot find it, see [the command is not found](docs/agent-guide.md#the-command-is-not-found).

### Connect your assistant

**Claude Code**

```bash
claude mcp add unscripted --scope user -- unscripted mcp --projects ~/Games
```

**Codex**

```bash
codex mcp add unscripted -- unscripted mcp --projects ~/Games
```

**Any other assistant, your own or your company's**

It works if the assistant can start a program on your computer and use it through MCP. Put this entry in the file where it keeps its MCP servers, with your own paths. `unscripted setup json --projects ~/Games` prints it with the paths filled in, and `unscripted setup json --write <file> --projects ~/Games` adds it to the file for you.

On a Mac. On Linux the paths begin with `/home/you` in place of `/Users/you`:

```json
{
  "mcpServers": {
    "unscripted": {
      "command": "/Users/you/.dotnet/tools/unscripted",
      "args": ["mcp", "--projects", "/Users/you/Games"]
    }
  }
}
```

On Windows, where nobody has tried it yet:

```json
{
  "mcpServers": {
    "unscripted": {
      "command": "C:\\Users\\you\\.dotnet\\tools\\unscripted.exe",
      "args": ["mcp", "--projects", "C:\\Users\\you\\Games"]
    }
  }
}
```

Where that file is, clients that name things differently, long calls, lists of allowed tools and what to do without MCP: [your own or your company's assistant](docs/agent-guide.md#your-own-or-your-companys-assistant).

### Check it

`unscripted doctor --config <file>` starts the server as that file says, and names what is wrong. Then start a new session and ask the assistant to run `doctor`. It should tell you what your computer can and cannot build.

## If you write C# yourself

A game is a normal .NET project: scenes in C#, levels in JSON, tests that run without a window. The engine has no UI framework in it and advances one frame at a time when you call `Engine.Tick`, so you can embed it.

- [Start in C#](docs/write-in-csharp.md)
- [Engine reference](docs/engine-reference.md): components, input, assets, level files, embedding
- [Scripting guide](docs/16-scripting.md) and [compiler warnings](docs/20-analyzer.md)
- [Sample games](docs/sample-games.md), and one to [play in the browser](https://joshuapeddle.com/UnscriptedEngine/)

## Links

- **For agents:** [llms.txt](llms.txt), [agent guide](docs/agent-guide.md), [every tool](docs/agent-tools.md)
- [How it compares with other engines](docs/compared-with-other-engines.md)
- [Report a problem](https://github.com/JoshuaPeddle/UnscriptedEngine/issues)
- Changing the engine itself: [AGENTS.md](AGENTS.md) and [docs](docs/README.md)

## Licence

[MIT](LICENSE). Notices for other people's code are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The demo art and sounds are [CC0](GameEngine.Demo/assets/LICENSE).
