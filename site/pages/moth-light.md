---
title: "Moth Light: one request, two assistants"
description: Two different AI assistants got the same request for a small game. What each one made, how long it took, and what they could not do.
---
# Moth Light: one request, two assistants

Two different AI assistants were asked for the same game. Nobody helped along the way. This is all they got:

> {{mothRequest}}

{{media}}

*Left: the first assistant's game. Right: the second assistant's. A small script steers both. There is no sound in the film.*

## What came out

| Result | First assistant | Second assistant |
|---|---|---|
| Time | 19 minutes | 10 minutes |
| Tests it wrote, all passing | 28 | 12 |
| Package | Mac, and one for Windows that nobody has run | Mac |
| Pictures, sounds, icon | made with the tools | made with the tools |

The first assistant had made the game once before, in 21 minutes. The problems it met led to fixes in the tools, so its second try is the one shown. [The full record]({{repo}}/blob/master/docs/moth-light-record.md) lists every number and where it comes from.

Both looked at their own screenshots and changed things. The second assistant's sky first came out as bright daylight, its moth looked like two eggs, and its bats could not reach the bottom of the screen, which made that a safe place to sit. It fixed all three.

## What went wrong or stayed undone

- The first assistant's game has a safe spot. A simple script scored well by staying near the top of the screen.
- Neither could hear the sounds it made, or run the finished package.
- On a Mac both games are silent without a separate sound library. That has changed since: games made now need no extra library.
- The Mac package is signed for local use only, so another Mac warns about it.
- The desktop window has the engine's own title and icon. That has changed since, too: a game's window now shows its own.

## A second experiment

One of the assistants was later asked for a small flying game in 3D. The tools have no 3D, so it wrote its own 3D drawing code in C# on top of the 2D engine. That shows how far plain C# can go. It is not 3D support: nothing in the engine or its tools helped with it. A separate set of tools for 3D is planned.

This is a demonstration, not a measurement. Your idea may take longer, or not work out.

[Make your own]({{site}}agents.md)
