---
title: "Moth Light: one paragraph, two assistants"
description: The same paragraph was given to two different AI assistants with only this engine's tools. What each one made, how long it took, and what they could not do.
---
# Moth Light: one paragraph, two assistants

Two different AI assistants got the same paragraph. Neither used anything but this engine's MCP tools to make the game, and nobody helped along the way.

> {{mothPrompt}}

{{media}}

*Left: the first assistant's game. Right: the second assistant's. A small script steers both.*

## What came out

| | First assistant | Second assistant |
|---|---|---|
| Time | 19 minutes | 10 minutes |
| Tests it wrote, all passing | 28 | 12 |
| Package | Mac, and one for Windows that nobody has run | Mac |
| Pictures, sounds, icon | made with the tools | made with the tools |

The first assistant had also made the game once before, in 21 minutes. The problems it hit led to fixes in the tools, so its second run is the one shown.

Both looked at their own screenshots and changed things. The second assistant's sky first came out as bright daylight, its moth looked like two eggs, and its bats could not reach the bottom of the screen, which made that corner a safe place to sit. It fixed all three.

## What went wrong or stayed undone

- The first assistant's game has a safe spot. A simple script scored well by staying near the top of the screen.
- Neither could hear the sounds it made, or run the finished package.
- On a Mac the game is silent without a separate sound library, SDL2_mixer.
- The Mac package is signed for local use only, so another Mac warns about it.
- The desktop window has the engine's own title and icon. A game cannot change those yet.

## A second experiment

One of the assistants was later asked for a small flying game in 3D. The tools have no 3D, so it wrote its own 3D drawing code in C# on top of the 2D engine. That shows how far plain C# can go. It is not 3D support: nothing in the engine or its tools helped with it. A separate MCP server for 3D is planned.

Two runs are a demonstration, not a measurement. Your idea may take longer, or not work out.

[Make your own]({{site}}agents.md)
