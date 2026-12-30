---
title: "{{name}}: a free 2D game engine your AI agent can use"
description: "{{tagline}} Free, MIT licensed, for Claude Code, Codex and any MCP client."
---
{{#html}}
<div class="hero">

{{/html}}
# Describe a 2D game. Your AI agent makes it.

{{name}} is a free 2D game engine that AI agents can use by themselves. Give Claude Code, Codex or any other MCP client an idea. It writes the game, draws the art, plays it, fixes what it finds and builds a package you can share.

{{#html}}
<p class="actions"><a class="button" href="{{site}}agents.md">Set it up</a> <a href="{{site}}play/">Play a sample game in the browser</a></p>

</div>
{{/html}}
{{^html}}
[Set it up]({{site}}agents.md) or [play a sample game in the browser]({{site}}play/).
{{/html}}

{{media}}

*The same paragraph, given to two different AI assistants. One took about 20 minutes and the other about 10. [What they made, and what went wrong]({{site}}moth-light.md).*

## Three steps

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0){{^published}} and git{{/published}}.

### 1. Install

{{> install}}

### 2. Connect your agent

{{> connect}}

[Every other client]({{site}}agents.md#any-other-stdio-mcp-client)

### 3. Type an idea

Start a new session and ask:

> Use the {{command}} tools. Run doctor first. Then make a game where I am a lighthouse keeper turning a beam of light to guide boats past rocks. It gets busier over time. Play it yourself, fix what is not fun, and build a desktop package.

You get an ordinary C# project in `~/Games`. It is yours to open, change, share or sell.

## What agents can and cannot do

{{> limits}}

The tools run code as you, like an agent with a shell. [What they may touch]({{site}}agents.md#what-it-may-touch).

## If you write C# yourself

Scenes in C#, levels in JSON, tests that run without a window, compiler warnings for common mistakes. [Start in C#]({{site}}csharp.md).

## Is it the right engine?

It is small, young and 2D only. If you want 3D, a visual editor to build in yourself, or a large community, another engine will serve you better. [An honest comparison]({{site}}compare.md).
