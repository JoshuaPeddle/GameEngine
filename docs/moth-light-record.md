# Record of the Moth Light runs

The numbers on the [Moth Light page](https://joshuapeddle.com/GameEngine/moth-light/) come from the logs of three runs on 2026-12-29. The logs are not published, because they hold paths and names from a private computer. This page lists what they say.

Two assistants took part. They are not named here. The first ran twice, the second once. Each run was started once and nobody typed anything until it ended.

## The request

All three runs got exactly this text:

> Make me this game and get it ready to hand to a friend:
>
> "Moth Light" (call the project MothLight) is a one-screen arcade game for phones held upright. You are a small glowing moth at night. Bits of pollen drift down and you catch them for points; bats swoop across and cost you one of three lives. It slowly gets faster. Drag to steer, arrow keys work too. When the lives are gone it shows the score and a tap starts again. It should look and feel like night time, with its own little pictures, a few sound effects and a proper app icon.
>
> I want tests that prove the rules work, and a desktop package I can send. Play it yourself and fix what is not fun or looks wrong before you call it done. At the end, tell me anything you could not do or had to work around.

## What the logs say

| | First assistant, run 1 | First assistant, run 2 | Second assistant |
|---|---|---|---|
| Time from start to final answer | 21 min 19 s | 19 min 5 s | 10 min 1 s |
| Tool calls | 75 | 66 | 87 |
| Calls that were refused or failed | 3 | 2 | 10 refused, and 3 builds or test runs that failed and were then fixed |
| Tests in the final run, all passing | 18 | 28 | 12 |
| Packages built | Mac | Mac, Windows | Mac |

- The first assistant had no other tools: its own were switched off. Every call in the second assistant's log is a call to this engine's tools.
- Part of the time was spent waiting, because other builds ran on the same computer. A Mac with an M4 chip and 16 GB of memory was used.
- Run 1 showed problems in the engine's tools that were fixed before run 2. The second assistant used a later version, commit `730944f`. So the times do not compare the assistants.
- The film on the site shows run 2 on the left and the second assistant's game on the right. A small script steers both.
- The tests were written by the assistants themselves. They show that the rules they chose work, not that the game is good.

## What was not checked

- Nobody ran the Windows package.
- Nobody listened to the sounds during the runs.
- Three runs of one small game say little about other games.
