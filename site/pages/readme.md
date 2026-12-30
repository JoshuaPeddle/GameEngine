<img src="site/assets/logo.svg" alt="" width="280">

# {{name}}

{{name}} is a free 2D game engine that AI agents can use by themselves. Describe a game to Claude Code, Codex or any other MCP client, and it creates the project, draws the art, plays the game, fixes what it finds and builds a package you can share.

[![Two versions of the same small arcade game: a glowing moth catches pollen under a full moon while a bat crosses the screen.](site/assets/moth-light.jpg)]({{site}}moth-light/)

*The same paragraph, given to two different AI assistants. One took about 20 minutes and the other about 10, using only this engine's tools. [Read the paragraph and what went wrong]({{site}}moth-light/).*

## Quick start

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0){{^published}} and git{{/published}}.

### 1. Install

{{> install}}

### 2. Connect your agent

{{> connect}}

Any other client that starts a stdio server works too: [setup for each client]({{site}}agents/).

### 3. Type an idea

Start a new session and ask:

> Use the {{command}} tools. Run doctor first. Then make a game where I am a lighthouse keeper turning a beam of light to guide boats past rocks. It gets busier over time. Play it yourself, fix what is not fun, and build a desktop package.

The game appears in `~/Games`. It is an ordinary C# project that you own and can open, change and put in git.

## What agents can and cannot do

{{> limits}}

**Anyone who can call the tools can run code as you.** They compile and run C#, like an agent with a shell. Files outside your games folder are refused when an agent asks for them, but this is not a sandbox. [How that works]({{site}}agents/#what-it-may-touch).

## If you write C# yourself

A game is a normal .NET project: scenes in C#, levels in JSON, tests that run without a window. The engine has no UI framework in it and advances one frame at a time when you call `Engine.Tick`, so you can embed it.

- [Start in C#]({{site}}csharp/)
- [Engine reference](docs/engine-reference.md): components, input, assets, level files, embedding
- [Scripting guide](docs/16-scripting.md) and [compiler warnings](docs/20-analyzer.md)
- [Sample games]({{site}}demos/), and one to [play in the browser]({{site}}play/)

## Links

- **For agents:** [llms.txt]({{site}}llms.txt), [agent guide]({{site}}agents.md), [every tool]({{site}}tools.md)
- [How it compares with other engines]({{site}}compare/)
- [Report a problem]({{repo}}/issues)
- Changing the engine itself: [AGENTS.md](AGENTS.md) and [docs](docs/README.md)

## Licence

The engine is [MIT licensed](LICENSE). Games you make with it are yours. Notices for other people's code are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The demo art and sounds are [CC0](GameEngine.Demo/assets/LICENSE).
