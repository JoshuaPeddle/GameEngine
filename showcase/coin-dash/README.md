# Coin Dash

A pixel platformer built with Unscripted. Collect all 24 coins on each of three courses and step through the glowing red gate. Try for a clean run with 72 coins and zero falls. Your time and falls appear at the end.

## Play

Unzip the Apple silicon build in Finder and open **Coin Dash.app** on the build Mac. To run the browser edition, serve the extracted browser package from a static web server and open its index page.

| Action | Keyboard | Touch or mouse |
| --- | --- | --- |
| Run | Hold A / D or Left / Right | Hold an arrow in the lower left |
| Jump | Space, W or Up | Tap Jump or slide upward while holding an arrow |
| Pause or resume | P | Tap the pause icon |
| Restart the game | R | Pause and tap Restart Game |
| Play again after finishing | Space | Tap the results screen |

Tap the playfield to reveal touch controls. Release the direction control between stages. If you miss a coin you can turn around and jump back for it. Falls return you to the last platform you landed on and you keep your coins.

## Develop

From this directory with the .NET 10 SDK installed, launch the desktop game or run the tests.

```sh
dotnet run --project src/CoinDash.Desktop
dotnet test tests/CoinDash.Tests
```

The C# scene is split across five files in `src/CoinDash`. MainScene defines the courses, physics, input and scoring. Canvas draws the pixel framebuffer. Sky draws parallax scenery. Sprites contains the character, coins, gates and platforms. Overlay draws the title, controls and results. The sound effects are listed in `assets.json`.

Replay `tests/recordings/PerfectDash.json` in Unscripted with play_start to watch a complete run. The NUnit suite also drives the game with keyboard events through every gate, checks the results and starts a fresh round.
