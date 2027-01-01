---
title: "{{name}}: tell an AI what game you want, and it makes the game"
description: "{{name}} is free. Describe a small 2D game to an AI assistant on your computer, and it draws, builds and plays the game for you."
---
{{#html}}
<div class="hero">

{{/html}}
# Tell an AI what game you want. It makes the game for you.

{{name}} gives an AI assistant what it needs to make small 2D games: it draws the pictures, writes the rules, plays the game to find what is wrong, and packs it so you can share it. It is free, and you do not need to know how to program.

{{#html}}
<p class="actions"><a class="button" href="#what-you-need">How to start</a> <a href="{{site}}coin-dash/play/">Play a game it made</a></p>
<p class="note">You need a computer and an AI assistant that can use tools. On a phone you can read this page, and start later.</p>

</div>
{{/html}}
{{^html}}
You need a computer and an AI assistant that can use tools.
{{/html}}

This is all somebody typed:

> {{coinRequest}}

{{coinPicture}}

*Eight minutes later the game was there, pictures and sounds included. [Play it]({{site}}coin-dash/play/), or read [how it was made and what went wrong]({{site}}coin-dash.md).*

## What you need

{{> needs}}

## How to start

{{> start}}

Prefer to do it by hand, or use another assistant? [Every step is in the agent guide]({{site}}agents.md).

## What it can and cannot do

{{> limits}}

The tools run code as you, like an assistant with a command line. [What they may touch]({{site}}agents.md#what-it-may-touch).

{{> yours}}

## More

- **Curious first?** [Play a sample game in the browser]({{site}}play/). A person wrote that one.
- **You write C#?** [Make a game by hand]({{site}}csharp.md), with tests that run without a window.
- **Is it the right one for you?** It is small, new and 2D only. [Compare it with other engines]({{site}}compare.md).
