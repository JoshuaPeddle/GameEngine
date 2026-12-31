<!-- Generated from site/pages/demos.md. Change that file, then run: dotnet run site/build.cs -- write -->

# Sample games

These games were written in C# with the engine, before the agent tools existed. Their code is in [`GameEngine.Demo`](https://github.com/JoshuaPeddle/UnscriptedEngine/tree/master/GameEngine.Demo).

## Play in the browser

[Play Emberbrook](https://joshuapeddle.com/UnscriptedEngine/play/). It opens the game directly, and **Q** leads to a menu with all the others. The first visit downloads the .NET runtime and the pictures, which takes a while on a slow connection. Progress is saved in that browser. This page needs JavaScript and WebAssembly.

## Run them on a desktop

```bash
git clone https://github.com/JoshuaPeddle/UnscriptedEngine.git
cd UnscriptedEngine
dotnet run --project GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Desktop
```

The menu also has a falling blocks game, Astral Relay, Pong, Brick Breaker, Snake and side-scrollers.

## Emberbrook

**Emberbrook RPG** is the first demo-menu entry. Choose New adventure or Continue.
Click to walk and interact; release the mouse and the action continues. **X** stops
an action; **M** repeats gathering. Backpack, Skills, and Journal tabs keep the
current activity running while you inspect your progress.

Complete four connected quests through the village, Sunken Halls, and Ashen Trail.
Gather ore, fish, and ash; use explicit recipe panels to craft equipment and batch
cook food. The **Broken Crossing** is a parallel project after Copper Promise:
pay Bram with materials or coins to open a shortcut and learn smoked trout.
Reinforced tools open a richer vein; an ash spear trades shield protection for
reach. Defeated bosses, a restored bell, a feast, and repaired crossings leave
persistent changes in the world.

The twelve-slot backpack stacks materials to five and smoked trout to two.
The bank supports all item types. **E** eats food; **T** switches the earned charm;
**S/L** save/load; **Q** returns to the menu. Safe village milestones autosave,
with a persistent status for failures. The Sound button mutes feedback cues.

This chapter uses version 6 saves and requires a fresh adventure for older saves.
Desktop saves live under local application data at
`GameEngine/Emberbrook/save.json`; browser disk saves are not supported yet.
See [the RPG play guide](https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/GameEngine.Demo/Emberbrook/README.md) for recipes, quests,
controls, and verification, and [the design plan](https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/GameEngine.Demo/Emberbrook/DESIGN.md)
for the chapter's rationale and remaining human playtest questions.

## Void Bastion

**Void Bastion** is available in the demo menu: a twelve-wave tower defence game
in the same neon sci-fi setting. Click a socket and a tower card to build. Pulse guns
handle light drones, Rail guns pierce armor and shields, Cryo slows groups, and Mortars
fire predictive splash shells. Every tower has three tiers and First / Strongest / Nearest
targeting; selling recovers 70% of its investment.

Press Space to send the next convoy. E triggers an ion storm that strips shields and slows
enemies; P pauses while you plan or build, and B toggles double speed. Arrow keys select
sockets, A/S/D/F build, U upgrades, X sells, T changes targeting, R restarts, and Q returns
to the menu. Clear rewards fund reinforcements and repair one point of core hull. Wardens
arrive on waves 4, 8, and 12 and deal six core damage if they escape.

`BastionBattle` owns deterministic combat and economy rules; `SceneVoidBastion` maps them
onto pooled engine entities and mouse/keyboard input. Tests play the campaign through
`Engine.Tick`, including victory, defeat, letterboxing, pause, speed, and economy checks.

## Void Siege

**Void Siege** is also available in the demo menu. Press Space to start a five-sector
arena campaign: automatic targeting, pursuing drones, strafing gunners, splitting enemies,
destructible cover, salvage repairs, upgrade choices, and a two-phase bullet-pattern boss.
Move with WASD or arrows, dash with Space, and use E for an EMP that clears nearby enemy
shots and stuns drones. Between sectors, choose F for more projectiles, G for firing and
movement speed, or H for armor and repairs. R restarts; Q returns to the menu.

The game runs through Core's movement and swept collision systems. It caps projectiles at
220 and reuses 128 particle entities. `SceneVoidSiegeTests` exercises combat, cover, abilities,
wave transitions, splitting, the boss, victory, and defeat through the headless engine.

## Void Salvage

**Void Salvage** is a three-sortie cargo extraction game using the Void fleet artwork.
Press Space to launch, move with WASD or arrows, and collect green cores on contact.
Cargo trails behind your tug and slows it down; return to the carrier ring to bank it
and repair one hull. Meet each sortie's quota before the 65-second jump window closes.
Space dashes and destroys raiders on contact. Enemy hits scatter recoverable cargo;
the carrier repels nearby raiders. Between sorties choose F for cargo capacity, G for
engine speed, or H for armor; every upgrade fully repairs the tug. R restarts, Q opens
the menu. Headless tests cover towing, banking, damage, swept ramming, upgrades,
the complete campaign, deadline failure, and scene navigation.
