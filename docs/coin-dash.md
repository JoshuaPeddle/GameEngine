<!-- Generated from site/pages/coin-dash.md. Change that file, then run: dotnet run site/build.cs -- write -->

# Coin Dash: a game from one sentence

Somebody typed this to an AI assistant that had Unscripted, and nothing else:

> Use the Unscripted tools to create a game called Coin Dash: a coin-collect platformer where you run, jump and collect coins.

Eight minutes and 22 seconds later, this was done:

[![A white cat with a red scarf in front of a sunset over a lake, with floating islands and gold coins ahead. Above it stands the title Coin Dash.](https://joshuapeddle.com/UnscriptedEngine/assets/coin-dash.jpg)](https://joshuapeddle.com/UnscriptedEngine/coin-dash/play/)

**[Play it in your browser](https://joshuapeddle.com/UnscriptedEngine/coin-dash/play/).** The first visit downloads about 7 MB. **A** and **D** or the arrows run, **Space** jumps, **P** pauses. On a phone, tap the game to get buttons.

## What came out

- Three stages with 72 coins, moving platforms, and a gate that opens when you have every coin of a stage.
- The pictures and the sounds are made by its own code. No art was given to it or downloaded.
- It played the game to the end itself: 72 of 72 coins, no falls, 61 seconds. The recording is [in the source](https://github.com/JoshuaPeddle/UnscriptedEngine/tree/master/showcase/coin-dash/tests/recordings) and replays exactly.
- It wrote five tests, packed the game for the Mac and the browser, and drew an icon.

The assistant was Codex with the model GPT-6.3 Astra at high reasoning effort, on 31 December 2026, with version 0.1.3 of the tools. Nobody typed anything until it was finished.

## What went wrong or stayed undone

- **It went around the engine.** It paints every pixel itself and wrote its own jumping. That looks good, but the editor has no level to show, and there is less to build on.
- **The browser version it packed stuttered,** because of all that painting. For this page the same code is compiled before it is published. That is a change to the build and not to the game.
- **It never opened the packages it made.** It said so.
- **It was not quite alone.** While it worked it looked around the computer and saw the file names of an earlier game called Coin Dash. It did not open any of them.

The code is [as it wrote it](https://github.com/JoshuaPeddle/UnscriptedEngine/tree/master/showcase/coin-dash/src/CoinDash). Only the version of the engine and one build file were changed for this page.

## The same sentence again

It is one run, and yours will be different. The same model without extra time to think made a smaller game with 18 coins in 97 seconds. Two other assistants got the same sentence and took 13 and 17 minutes. Their games are plainer, and both use the engine's levels, so they can be opened and changed in the editor. Those two also ran into a bug in the engine, each on its own, which is being fixed.

[Make your own](https://joshuapeddle.com/UnscriptedEngine/agents.md), or read about [an earlier request that two assistants got](https://joshuapeddle.com/UnscriptedEngine/moth-light.md).
