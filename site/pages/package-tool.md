# {{name}}

{{tagline}}

{{name}} is a free, MIT licensed 2D game engine with an MCP server. Claude Code, Codex and any other stdio MCP client can use it to write a game, draw its art, play it without a window, look at screenshots, run its tests and build packages for desktop, browser and Android.

![Two versions of the same small arcade game: a glowing moth catches pollen under a full moon.]({{raw}}site/assets/moth-light.jpg)

*Two AI assistants got the same request. These are their games, made in 19 and 10 minutes. [What went wrong]({{site}}moth-light/).*

## Start

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

{{> install}}

{{> connect}}

**Any other assistant**

`{{command}} setup json --projects ~/Games` prints the entry for it. [Your own or your company's assistant]({{site}}agents.md#your-own-or-your-companys-assistant)

Start a new session and describe a game. [Setup for other clients, first steps and common mistakes]({{site}}agents/).

## What agents can and cannot do

{{> limits}}

The tools compile and run C# as the user who started them. This is not a sandbox.

{{> yours}}

## More

- [Every tool]({{site}}tools/)
- [Write a game in C# without an agent]({{site}}csharp/)
- [Source]({{repo}}) and [issues]({{repo}}/issues)

<!-- mcp-name: {{registryName}} -->
