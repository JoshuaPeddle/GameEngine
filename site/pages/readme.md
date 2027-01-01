<img src="site/assets/icon.svg" alt="" width="72">

# {{name}}

**Tell an AI assistant what game you want, and it makes the game for you.** {{name}} gives the assistant what it needs to make small 2D games: it draws the pictures, writes the rules, plays the game to find what is wrong, and packs it so you can share it. {{name}} is free and open source.

This is all somebody typed:

> {{coinRequest}}

[![{{coinAlt}}](site/assets/coin-dash.jpg)]({{site}}coin-dash/play/)

*Eight minutes later the game was there, pictures and sounds included. [Play it in your browser]({{site}}coin-dash/play/), or read [how it was made and what went wrong]({{site}}coin-dash/).*

## What you need

{{> needs}}

## Start

{{> start}}

Prefer to do it by hand? [The steps are below](#set-it-up-by-hand).

## What it can and cannot do

{{> limits}}

**Anyone who can call the tools can run code as you.** They compile and run C#, like an assistant with a command line. Files outside your games folder are refused when an assistant asks for them, but this is not a sandbox. [How that works]({{site}}agents/#what-it-may-touch).

{{> yours}}

## Set it up by hand

This is for people who are at home on a command line. You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0){{^published}} and git{{/published}}.

### Install

{{> install}}

### Connect your assistant

{{> connect}}

**Any other assistant, your own or your company's**

It works if the assistant can start a program on your computer and use it through MCP. Put this entry in the file where it keeps its MCP servers, with your own paths. `{{command}} setup json --projects ~/Games` prints it with the paths filled in, and `{{command}} setup json --write <file> --projects ~/Games` adds it to the file for you.

{{> entry}}

Where that file is, clients that name things differently, long calls, lists of allowed tools and what to do without MCP: [your own or your company's assistant]({{site}}agents.md#your-own-or-your-companys-assistant).

### Check it

`{{command}} doctor --config <file>` starts the server as that file says, and names what is wrong. Then start a new session and ask the assistant to run `doctor`. It should tell you what your computer can and cannot build.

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

[MIT](LICENSE). Notices for other people's code are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The demo art and sounds are [CC0](GameEngine.Demo/assets/LICENSE).
