<!-- Generated from site/tools.json. Change that file, then run: dotnet run site/build.cs -- write -->

# Every tool

This page is generated from the list the MCP server gives its clients, so names, arguments and descriptions are the server's own words. There are 29 tools. If your client shows something different, your client is right about the version you have.

New here? Start with the [agent guide](https://joshuapeddle.com/UnscriptedEngine/agents.md).

| Tool | What it does | Effect |
|---|---|---|
| [`project_create`](#project_create) | Create a game project | changes |
| [`project_open`](#project_open) | Open a project | changes |
| [`project_inspect`](#project_inspect) | Look over the open project | reads |
| [`project_configure`](#project_configure) | Change name, identifiers, version, orientation, icon or engine | changes |
| [`engine_reference`](#engine_reference) | Look up the engine | reads |
| [`doctor`](#doctor) | Check what this machine can do | reads, uses the network |
| [`files_find`](#files_find) | List or search files | reads |
| [`files_read`](#files_read) | Read a file | reads |
| [`files_write`](#files_write) | Create or replace a file | can replace or delete |
| [`files_edit`](#files_edit) | Change part of a file | can replace or delete |
| [`files_delete`](#files_delete) | Delete files | can replace or delete |
| [`files_move`](#files_move) | Move or rename a file | changes |
| [`level_read`](#level_read) | Read a level | reads |
| [`level_edit`](#level_edit) | Edit or create a level | can replace or delete |
| [`assets_list`](#assets_list) | List the game's pictures and sounds | reads |
| [`asset_add`](#asset_add) | Add or replace a picture or sound | changes, uses the network |
| [`game_build`](#game_build) | Compile and check the game | changes, uses the network |
| [`play_start`](#play_start) | Start playing a scene or level | changes, uses the network |
| [`play_step`](#play_step) | Advance the running game | changes |
| [`play_save`](#play_save) | Save what was played as a recording | changes |
| [`play_stop`](#play_stop) | Stop the running game | changes |
| [`tests_run`](#tests_run) | Run the project's tests | changes, uses the network |
| [`job_wait`](#job_wait) | Wait for a running job | reads |
| [`job_cancel`](#job_cancel) | Stop a running job | changes |
| [`release_check`](#release_check) | Check what stands in the way of a release | reads |
| [`release_build`](#release_build) | Build a release package | changes, uses the network |
| [`history`](#history) | See what was done | reads |
| [`undo`](#undo) | Undo the last change | can replace or delete |
| [`redo`](#redo) | Redo the last undone change | can replace or delete |

**Effect** repeats what the server declares: *reads* leaves everything as it is, *changes* does something, such as add a file or move a game forward, and *can replace or delete* is marked destructive. Changes to a project's files can be undone. *Uses the network* mostly means that the .NET SDK may download packages, or that it runs the game's own code.

## project_create

Create a game project. *changes.*

Makes a new 2D game in the projects folder and opens it. It starts as a small working game (one scene, one level, a movable player, passing tests) with desktop, browser, Android and iOS versions, and carries its own copy of the engine packages. Replace its scene, level and tests with the game you want, or start empty.

Arguments:

- `name` (string, required): Project and C# namespace name: letters, digits, underscores and dots, starting with a letter. Example: SpaceJelly.
- `displayName` (string): Name players see. Defaults to the project name.
- `applicationId` (string): Store identifier like com.mystudio.spacejelly, the same on Android and iOS. Without one the project keeps a placeholder that stores reject.
- `orientation` (one of `any`, `landscape`, `portrait`): Which way a phone is held. Defaults to any.
- `empty` (boolean): Start with an empty scene, without the sample's level, pictures, sound and tests. Better for a game that is nothing like the sample. Defaults to false.

## project_open

Open a project. *changes.*

Opens a game in the projects folder; the other operations then act on it. Without a name, lists the projects and says which is open. Opening another project stops a running game.

Arguments:

- `name` (string): Folder name of the project.

## project_inspect

Look over the open project. *reads.*

Describes the open project: scenes, levels, assets, platforms, tests, identifiers and settings, plus content problems such as a level the engine would refuse or a texture file that is missing.

No arguments.

## project_configure

Change name, identifiers, version, orientation, icon or engine. *changes.*

Sets the game's display name, store identifier, version, build number, orientation or icon in every platform's own files at once. Only what is given changes. Can also move the game to the engine this server brings. Undoable.

Arguments:

- `displayName` (string): Name players see, 1 to 60 characters.
- `applicationId` (string): Store identifier like com.mystudio.spacejelly. It cannot change after the first store release.
- `version` (string): Version players see, like 1.0 or 1.2.3.
- `buildNumber` (integer): Whole number that has to go up with every store upload.
- `orientation` (one of `any`, `landscape`, `portrait`)
- `icon` (string): Path in the project of a square picture for the app icon, at least 512 pixels, better 1024. Every platform's icon is made from it.
- `updateEngine` (boolean): Use the engine that comes with this server, in place of the one the game was made with. Run the tests afterwards.

## engine_reference

Look up the engine. *reads.*

Explains how to write games for this engine. Topics: 'overview' (start here: how a game fits together, with a complete example scene), 'look' (read it before the first scene too: a polished game with pixel art, light, animation and a HUD, as a complete example), 'components', 'input', 'physics', 'levels', 'assets', 'testing', 'effects', 'types' (every public type). Or give type names, such as Entity or CameraEffects, for their public members; SkiaSharp's types are here too. Ask for everything you need at once.

Arguments:

- `topics` (list of strings, required): Topics and type names, like ["overview", "input", "CText"].

## doctor

Check what this machine can do. *reads, uses the network.*

Tries out what building, playing, testing and packaging need on this machine (SDKs, workloads, rendering, fonts, network, disk) and says how to fix each gap. Its only network use is one request to nuget.org.

No arguments.

## files_find

List or search files. *reads.*

Lists the project's files, or with 'text' the lines that contain it. Build output and git's own files are left out.

Arguments:

- `pattern` (string): Only files whose path matches, where \* matches anything. Example: \*.cs or src/MyGame/levels/\*.
- `text` (string): Only lines containing this, ignoring case.

## files_read

Read a file. *reads.*

Reads a text file, or shows an image. 'complete' says whether the end of the file was reached; if not, go on from 'nextLine', and from 'nextCharacter' when a very long line was cut. The 'revision' can be given when changing the file, to be sure nobody else did in between.

Arguments:

- `path` (string, required): Path relative to the project, like src/MyGame/MainScene.cs.
- `fromLine` (integer): First line to return, from 1.
- `lines` (integer): Most lines to return. Defaults to 400.
- `fromCharacter` (integer): Where in the first line to start, from 1. Only for a line that was cut before.

## files_write

Create or replace a file. *can replace or delete.*

Writes a whole text file. A file that already exists is only replaced if this session has read or written it as it now is, so nobody else's change is lost. Level files and assets.json are checked by the engine's own rules first and refused with the reason. Undoable.

Arguments:

- `path` (string, required): Path relative to the project. Missing folders are made.
- `content` (string, required): The complete new content.
- `revision` (string): Refuse if the file is no longer at this revision.

## files_edit

Change part of a file. *can replace or delete.*

Replaces exact pieces of text in one file or several. All replacements are made or none. Level files and assets.json are checked before they are saved. Undoable. Example: {"path":"src/MyGame/MainScene.cs","edits":[{"find":"int lives = 3;","replace":"int lives = 5;"}]}

Arguments:

- `edits` (list of objects, required): Replacements, made in order.
  - `path` (string): Only to change another file than 'path' in the same call.
  - `find` (string, required): Exact text to find, including indentation. It has to occur exactly once unless 'all' is true.
  - `replace` (string, required): Text to put in its place. Empty deletes it.
  - `all` (boolean): Replace every occurrence.
  - `times` (integer): Refuse unless it occurs exactly this often, and replace all of them.
- `path` (string): File to change, relative to the project.
- `revision` (string): Refuse if the file is no longer at this revision. Only when one file is changed.

## files_delete

Delete files. *can replace or delete.*

Deletes files from the project: code, levels, images, sounds. As with replacing, each file has to be as this session last read or wrote it. Undoable. Fix what referred to them, such as entries in assets.json.

Arguments:

- `paths` (list of strings, required): Paths relative to the project.

## files_move

Move or rename a file. *changes.*

Moves or renames one file inside the project, of any kind. Refuses to overwrite. Undoable. Text that refers to the old path is not changed.

Arguments:

- `from` (string, required)
- `to` (string, required)

## level_read

Read a level. *reads.*

Reads a level's entities with their numbers, tags and components. A long level comes in parts; a filter keeps the numbers of the whole level.

Arguments:

- `level` (string, required): Path like src/MyGame/levels/level1.json, or just level1.
- `tag` (string): Only entities with this tag.
- `component` (string): Only entities that have this component type.
- `from` (integer): First entity number to return, from 1.
- `limit` (integer): Most entities to return. Defaults to 60, at most 300.

## level_edit

Edit or create a level. *can replace or delete.*

Changes a level's entities and components, or makes a new level. All changes in one call are made together or not at all, checked by the engine's own rules, and undone as one. Components, with required properties marked \*: CTransform (position\*, velocity, scale, rotation, layer, onScreen); CBoundingBox (size\*, blockVision\*, blockMovement\*); CAnimation (animationName\*, flipX); CLight (radius, color, strength, flicker, castsShadows); CInput; CMovement (speed\*, maxSpeed\*); CText (text, size); CCamera (position, zoom); CGravity (acceleration). Vectors are { "x": 0, "y": 0 } in virtual pixels from the top left, y down. A position is the top left of the bounding box, or the sprite's centre when there is no box. Example: {"level":"level2","create":true,"changes":[{"action":"map","map":{"tileSize":32,"rows":["########","#..o...#","########"],"legend":{"#":{"tag":"wall","components":[{"type":"CAnimation","animationName":"Block"},{"type":"CBoundingBox","size":{"x":32,"y":32},"blockMovement":true}]},"o":{"tag":"pickup","components":[{"type":"CAnimation","animationName":"Pickup"},{"type":"CBoundingBox","size":{"x":16,"y":16}}]}}}},{"action":"add","tag":"sign","components":[{"type":"CTransform","position":{"x":48,"y":48}}]}]}

Arguments:

- `level` (string, required): Path like src/MyGame/levels/level1.json, or just level1.
- `changes` (list of objects, required)
  - `action` (one of `add`, `remove`, `set`, `unset`, `retag`, `move`, `metadata`, `map`, required): add: a new entity from tag and components. remove: delete entities. set: add a component, or change only the given properties of one that is there (null clears a property). unset: remove the component named by type. retag: rename to newTag. move: change spawn order to position 'to'. metadata: change the level's name, version, description or properties. map: place many entities from rows of characters.
  - `entity` (integer): Number of the entity to act on, counted from 1 as level_read shows it. Numbers mean the level as it was before this call, even after earlier changes in the same call.
  - `tag` (string): For add: the new entity's tag. Otherwise acts on every entity with this tag, instead of 'entity'.
  - `components` (list of objects): For add: the components, each an object with a "type".
  - `map` (object): For map: the whole layout. Each entity stands in the middle of its cell.
    - `rows` (list of strings, required): One string per row, one character per cell, like ["#..#","####"]. A dot or a space is empty.
    - `legend` (object, required): What each character places, like {"#":{"tag":"wall","components":[...]}}.
    - `tileSize` (number, required): Virtual pixels per cell, across and down.
    - `x` (number): Left edge of the first column. Defaults to 0.
    - `y` (number): Top edge of the first row. Defaults to 0.
    - `replace` (boolean): First remove every entity with a tag from the legend, so that a changed map can be sent again.
  - `repeat` (object): For add: lay out copies in a grid, offsetting each one's position. Saves writing a wall tile by tile.
    - `columns` (integer, required): Copies across.
    - `rows` (integer): Copies down. Defaults to 1.
    - `stepX` (number): Virtual pixels between columns.
    - `stepY` (number): Virtual pixels between rows.
  - `component` (object): For set: the component with its "type" and the properties to change.
  - `type` (string): For unset: the component type, like CMovement.
  - `newTag` (string): For retag: the new tag.
  - `to` (integer): For add and move: the position in spawn order, from 1. Later entities draw on top. Defaults to the end.
  - `metadata` (object): For metadata: any of name, version, description, properties.
- `create` (boolean): Make the level if it does not exist yet.
- `revision` (string): Refuse if the level is no longer at this revision.
- `dryRun` (boolean): Check the changes and report the result without writing anything.

## assets_list

List the game's pictures and sounds. *reads.*

Lists every animation with its size and frames, every sound, which levels use them, files that nothing names, and problems such as a missing file.

No arguments.

## asset_add

Add or replace a picture or sound. *changes, uses the network.*

Adds a picture or a sound to the game and names it in assets.json. Give exactly one source: a file, inline base64, pixels (pixel art as text), shapes (vector drawing), tones (a sound effect) or generate (an image from ComfyUI, when the user runs it). A picture becomes an animation called 'name', ready for CAnimation and GetAnimation(name); pictures are shown back. Undoable. Example: {"name":"Coin","shapes":{"width":32,"height":32,"frames":[[{"kind":"circle","cx":16,"cy":16,"r":14,"fill":"#ffcc00","stroke":"#805000"}]]}} or {"name":"Pickup","tones":[{"wave":"square","frequency":660,"seconds":0.07},{"wave":"square","frequency":990,"seconds":0.12}]} or {"name":"Hero","pixels":{"palette":{"#":"#1d2b53"},"frames":[[".##.","####"]]}}

Arguments:

- `name` (string, required): Name the game uses: letters, digits and underscores, like Player or CoinPickup.
- `file` (string): Path in the project, or a full path inside the projects folder or a folder the server was started with --import-from. PNG, JPEG, WAV, OGG or MP3.
- `base64` (string): The file itself as base64, up to 5 MB.
- `pixels` (object): Pixel art: a palette, and rows of characters for each frame.
  - `palette` (object, required): Colour of each character used in the frames, like { "#": "#1d2b53", "o": "#ffa300" }. A dot or a space is transparent.
  - `frames` (list of arrays, required): One list of rows per animation frame, one character per pixel. Every row and frame is the same size. Example: [[".##.","#oo#",".##."]].
  - `scale` (integer): How many image pixels each drawn pixel becomes, 1 to 32. Defaults to 4.
- `shapes` (object): A vector drawing: a size, and a list of shapes for each frame.
  - `width` (integer, required): Width of one frame in pixels.
  - `height` (integer, required): Height in pixels. Defaults to the width.
  - `frames` (list of arrays, required): One list of shapes per animation frame, drawn in order on a transparent background.
- `tones` (list of objects): Tones played one after another. A pickup: square 660 for 0.07 s, then square 990 for 0.12 s.
  - `wave` (one of `sine`, `square`, `triangle`, `saw`, `noise`): sine is soft, square and saw are retro, noise is for hits and explosions. Defaults to square.
  - `frequency` (number, required): Pitch in hertz, 20 to 12000. 440 is a middle A. For noise, how bright it is.
  - `toFrequency` (number): Pitch to slide to: up for a jump or pickup, down for a shot or a fall.
  - `seconds` (number, required): Length, 0.01 to 5 seconds.
  - `volume` (number): 0 to 1. Defaults to 0.5.
- `generate` (object)
  - `prompt` (string, required): What to draw. Say it is a single game sprite on a plain background for a character or an object.
  - `avoid` (string): What to avoid.
  - `size` (integer): Side of the square image, a multiple of 64 from 256 to 1024. Defaults to 512.
  - `removeBackground` (boolean): Cut the subject out of its background. Defaults to true.
  - `checkpoint` (string): Checkpoint file name in ComfyUI. Defaults to Stable Diffusion 1.5.
  - `seed` (integer): Repeat a number to get the same picture again.
- `frames` (integer): For an imported picture that is a strip: how many frames it holds, left to right.
- `frameDelayMs` (integer): Milliseconds each frame shows. Defaults to 120.
- `replace` (boolean): Replace the picture or sound that already has this name.
- `credit` (string): For a file someone else made: who, where it is from and its licence, like 'Kenney, kenney.nl, CC0'. Kept in asset-sources.json.
- `waitSeconds` (integer): Seconds to wait for a generated image before answering that the job is still running, 0 to 300. Defaults to 45.

## game_build

Compile and check the game. *changes, uses the network.*

Compiles the game with the real compiler and checks every level and asset. Returns errors and warnings with file, line and column. The first build of a project downloads its packages from nuget.org.

Arguments:

- `waitSeconds` (integer): Seconds to wait before answering that the job is still running, 0 to 300. Defaults to 45. Then ask job_wait.

## play_start

Start playing a scene or level. *changes, uses the network.*

Builds the game and starts a scene in a separate process with no window, paused at tick 0, then runs any steps given. Returns a screenshot and the game's state: scene properties, entities (values at their usual default are left out), faults, log output, sounds played, timings, and which code is slow when some is. Without a scene it starts the one the game ships with. A level starts on its own, without scene code. Time only passes in steps, so the same steps give the same result. Replaces a game that is already running. Example: {"steps":[{"hold":["Right"],"ticks":60},{"hold":["Space"],"ticks":5},{"ticks":30,"screenshot":true}]}

Arguments:

- `scene` (string): Scene class name.
- `level` (string): Level to show without a scene, like levels/level1.json.
- `steps` (list of objects): Steps to run straight away.
  - `ticks` (integer): Ticks to simulate in this step. Defaults to 1, or 2 for a tap and 10 for a drag.
  - `hold` (list of strings): Keys held down for the whole step: A to Z, Space, Up, Down, Left, Right. A key also held in the next step is not released in between.
  - `tap` (object): Press the pointer here when the step starts and release it when the step ends.
    - `x` (number, required): Horizontal position in the scene's virtual pixels.
    - `y` (number, required): Vertical position in the scene's virtual pixels, down from the top.
  - `drag` (object): Press at 'from', move in a straight line over the step, release at 'to'.
    - `from` (object, required)
      - `x` (number, required): Horizontal position in the scene's virtual pixels.
      - `y` (number, required): Vertical position in the scene's virtual pixels, down from the top.
    - `to` (object, required)
      - `x` (number, required): Horizontal position in the scene's virtual pixels.
      - `y` (number, required): Vertical position in the scene's virtual pixels, down from the top.
  - `screenshot` (boolean): Take a screenshot when this step ends. Only the first 4 of a call are taken, and one of how it ends.
- `seed` (integer): Set on the scene's 'public int Seed { get; set; }' before it starts, for repeatable randomness.
- `recording` (string): A recording made by play_save to run again instead, as a path in the project, or 'last' for the most recent game played in this project. Any steps given are played after it.
- `tickRate` (integer): Simulated ticks per second, 10 to 240. Defaults to 60.
- `width` (integer): Width of a level shown on its own. Defaults to the start scene's.
- `height` (integer): Height of a level shown on its own. Defaults to the start scene's.
- `saves` (one of `fresh`, `keep`, `real`): Where the game saves. fresh (the default): in a folder of its own that is empty at the start, so that the same steps end the same way. keep: in that folder as the last play left it, to try out loading. real: in the player's real folders, which can change or lose their progress.
- `view` (object)
  - `tags` (list of strings): Entity tags to describe in full. Omit for every tag that has at most 3 entities.
  - `limit` (integer): Most entities to describe in full. Defaults to 20, at most 200.
  - `showBoxes` (boolean): Outline every bounding box in screenshots.
  - `imageSize` (integer): Longest side of a screenshot in pixels. Defaults to 640, at most 1600.
- `screenshot` (boolean): Take a screenshot at the end. Defaults to true.
- `waitSeconds` (integer): Seconds to wait before answering that the job is still running, 0 to 300. Defaults to 45. Then ask job_wait.

## play_step

Advance the running game. *changes.*

Plays the running game forward with scripted input (keys held, taps, and drags for swiping or pulling) and returns the new state and a screenshot. The game stays the one play_start built: 'changedSinceBuild' names files that have changed since, which only another play_start picks up. Example: {"steps":[{"hold":["Right"],"ticks":30},{"tap":{"x":100,"y":80}},{"drag":{"from":{"x":100,"y":200},"to":{"x":300,"y":200}},"ticks":12},{"ticks":60,"screenshot":true}]}

Arguments:

- `steps` (list of objects, required)
  - `ticks` (integer): Ticks to simulate in this step. Defaults to 1, or 2 for a tap and 10 for a drag.
  - `hold` (list of strings): Keys held down for the whole step: A to Z, Space, Up, Down, Left, Right. A key also held in the next step is not released in between.
  - `tap` (object): Press the pointer here when the step starts and release it when the step ends.
    - `x` (number, required): Horizontal position in the scene's virtual pixels.
    - `y` (number, required): Vertical position in the scene's virtual pixels, down from the top.
  - `drag` (object): Press at 'from', move in a straight line over the step, release at 'to'.
    - `from` (object, required)
      - `x` (number, required): Horizontal position in the scene's virtual pixels.
      - `y` (number, required): Vertical position in the scene's virtual pixels, down from the top.
    - `to` (object, required)
      - `x` (number, required): Horizontal position in the scene's virtual pixels.
      - `y` (number, required): Vertical position in the scene's virtual pixels, down from the top.
  - `screenshot` (boolean): Take a screenshot when this step ends. Only the first 4 of a call are taken, and one of how it ends.
- `view` (object)
  - `tags` (list of strings): Entity tags to describe in full. Omit for every tag that has at most 3 entities.
  - `limit` (integer): Most entities to describe in full. Defaults to 20, at most 200.
  - `showBoxes` (boolean): Outline every bounding box in screenshots.
  - `imageSize` (integer): Longest side of a screenshot in pixels. Defaults to 640, at most 1600.
- `screenshot` (boolean): Take a screenshot at the end. Defaults to true.

## play_save

Save what was played as a recording. *changes.*

Saves the running game's scene, seed and every input so far as a file in the project. play_start can run it again and says whether it ended the same way. Undoable.

Arguments:

- `path` (string, required): Where to save it, like tests/recordings/win.json. An existing file is not replaced.

## play_stop

Stop the running game. *changes.*

Ends the running game's process. Nothing in the project changes.

No arguments.

## tests_run

Run the project's tests. *changes, uses the network.*

Builds and runs the project's own tests. Returns counts, and for each failure its message and the file and line. Compile errors come back as diagnostics. What the tests save goes to a folder of their own, empty at the start, and not to the player's real ones.

Arguments:

- `filter` (string): Only tests whose full name contains this.
- `timeoutSeconds` (integer): Stop the tests after this long, 10 to 1800 seconds. Defaults to 300.
- `saves` (one of `fresh`, `keep`, `real`): Where the game saves while it is tested: fresh, keep or real, as in play_start.
- `waitSeconds` (integer): Seconds to wait before answering that the job is still running, 0 to 300. Defaults to 45. Then ask job_wait.

## job_wait

Wait for a running job. *reads.*

Waits for a job that an earlier call reported as still running, and returns its result as that call would have. Also finds results of jobs that finished in an earlier session.

Arguments:

- `job` (string, required): The job id.
- `waitSeconds` (integer): Seconds to wait before reporting that it is still running, 0 to 300. Defaults to 45.

## job_cancel

Stop a running job. *changes.*

Stops a running build, test run or package job and the processes it started.

Arguments:

- `job` (string, required): The job id.

## release_check

Check what stands in the way of a release. *reads.*

Lists what would make a store or a build refuse the game (blocker), what would ship but look unfinished (warning), and what only a person can do, such as opening a store account (person). Each has a fix. It does not compile or test; use game_build and tests_run for that.

Arguments:

- `platforms` (list of strings): Platforms to check. Defaults to all the project has.

## release_build

Build a release package. *changes, uses the network.*

Builds an optimized package for one platform into the project's artifacts folder: desktop (a program that needs nothing installed), browser (a zip for any web host or itch.io), Android (.apk to install or .aab for Google Play) or iOS (.ipa when signed, otherwise a simulator app). Nothing is uploaded. 'signing' says whose key the finished file carries, read back from the file. The first build for a platform downloads its packages and can take several minutes; it continues as a job.

Arguments:

- `platform` (one of `desktop`, `browser`, `android`, `ios`, required)
- `runtime` (string): Desktop only: osx-arm64, osx-x64, win-x64, win-arm64, linux-x64 or linux-arm64. Defaults to this machine's.
- `appBundle` (boolean): Android only: make an .aab for Google Play instead of an .apk.
- `androidSigning` (string): Android only: name of the user's signing file, without its extension, to sign with their own key. The user sets it up with --signing-file when starting the server. Without it, a debug key that stores refuse is used.
- `iosSigning` (object): iOS only: make a signed .ipa for devices.
  - `certificate` (string, required): Name of the signing certificate in the login keychain, like 'Apple Distribution: Studio (TEAMID)'.
  - `profile` (string, required): Name of the installed provisioning profile.
- `waitSeconds` (integer): Seconds to wait before answering that the job is still running, 0 to 300. Defaults to 45. Then ask job_wait.

## history

See what was done. *reads.*

Lists what was done to this project, newest last, by this and earlier sessions, and names the changes that undo and redo would take next.

Arguments:

- `limit` (integer): How many events to return, 1 to 200. Defaults to 30.

## undo

Undo the last change. *can replace or delete.*

Takes back the most recent change made to the project's files through these operations, whichever session made it. Refuses, and touches nothing, if one of the files was changed since by something else.

Arguments:

- `skipBlocked` (boolean): When a change is blocked, because its files were changed since by something else, leave it as it is, forget it and take the next one instead.

## redo

Redo the last undone change. *can replace or delete.*

Makes the change that undo last took back again.

Arguments:

- `skipBlocked` (boolean): When a change is blocked, because its files were changed since by something else, leave it as it is, forget it and take the next one instead.
