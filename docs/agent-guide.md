<!-- Generated from site/pages/agents.md. Change that file, then run: dotnet run site/build.cs -- write -->

# Agent guide

GameEngine is a free, MIT licensed 2D game engine with an MCP server. With its tools you can take a game from one sentence to a tested package without any other tool. This page is all you need to set it up. You may be a person or an agent: the steps are the same. **If you are an agent setting this up for someone,** tell them what you are about to install and where, do steps 1 and 2, and ask them to start a new session.

- Plain text of this page: https://joshuapeddle.com/GameEngine/agents.md
- Every tool with its arguments: https://joshuapeddle.com/GameEngine/tools.md
- Everything in one file: https://joshuapeddle.com/GameEngine/llms-full.txt

## What you need

- The **.NET 10 SDK**. Check with `dotnet --list-sdks`: one line has to start with `10.`. Get it from https://dotnet.microsoft.com/download/dotnet/10.0.
- **git**, to fetch the source.
- A folder for games, such as `~/Games`. It is made if it does not exist. It cannot be your home folder or a whole disk.
- A connection to nuget.org for the first build of a game.
- About 1.5 GB of disk space, and more once you build packages.
- macOS or Linux. Windows is meant to work and has not been tested.

You do not need a display, a graphics card, an account or an API key.

## 1. Install

The tool is **not on nuget.org yet**, so there is no install command to give you. Until there is, build it from source. This takes a few minutes and puts everything in one folder:

```bash
git clone https://github.com/JoshuaPeddle/GameEngine.git
cd GameEngine
git fetch origin pull/113/head
git checkout FETCH_HEAD
dotnet publish GameEngine.Editor.Mcp -c Release -o ~/.gameengine/mcp
```

The two `git` lines in the middle fetch [pull request 113](https://github.com/JoshuaPeddle/GameEngine/pull/113), because the agent tools are still under review and not in the main branch.

A note about verifying workloads at the end is harmless. The last line of output names the folder. Check it:

```bash
dotnet ~/.gameengine/mcp/GameEngine.Editor.Mcp.dll --help
```

It prints the options and exits. If it prints an error instead, see [mistakes and recovery](#mistakes-and-recovery).

## 2. Connect your client

The server speaks MCP on its standard input and output. The client starts it. There is no port and nothing to keep running.

### Claude Code

```bash
claude mcp add gameengine --scope user -- dotnet ~/.gameengine/mcp/GameEngine.Editor.Mcp.dll --projects ~/Games
claude mcp list
```

The list should show `gameengine` as connected. **Start a new session**: one that was already open may not see the tools until you run `/mcp` in it and reconnect. Tools appear with the prefix `mcp__gameengine__`, for example `mcp__gameengine__doctor`.

Claude Code asks before each new tool. To allow all of this server's tools for one session, start it with `claude --allowedTools "mcp__gameengine"`. Read [what it may touch](#what-it-may-touch) first.

### Codex

```bash
codex mcp add gameengine -- dotnet ~/.gameengine/mcp/GameEngine.Editor.Mcp.dll --projects ~/Games
```

`codex mcp list` shows it as enabled, which does not prove that it starts. Then add one line by hand, `startup_timeout_sec = 30`, because the default of 10 seconds can be too short. The entry in `~/.codex/config.toml` then looks like this, with your own full paths:

```toml
[mcp_servers.gameengine]
command = "dotnet"
args = ["/Users/you/.gameengine/mcp/GameEngine.Editor.Mcp.dll", "--projects", "/Users/you/Games"]
startup_timeout_sec = 30
```

Codex ends a tool call after 60 seconds unless `tool_timeout_sec` says otherwise. The server answers within about 45 seconds and hands longer work to `job_wait`, so the default is enough as long as you do not ask for a longer `waitSeconds`.

### Any other stdio MCP client

Most clients take a JSON entry like this one. The file it goes in, and the name of the outer key, depend on the client:

```json
{
  "mcpServers": {
    "gameengine": {
      "command": "dotnet",
      "args": ["/Users/you/.gameengine/mcp/GameEngine.Editor.Mcp.dll", "--projects", "/Users/you/Games"]
    }
  }
}
```

Use full paths. Clients start the server without a shell, so `~` is not expanded for the program itself. In VS Code the outer key is `servers`, in `.vscode/mcp.json`.

### No MCP client

Every tool is also a command that takes JSON and prints JSON. Run these in the folder you cloned. The first one also compiles, so it takes about a minute. This makes a game, reads the engine's overview, checks the game, plays one second of it and runs its tests:

```bash
play() { dotnet run --project GameEngine.Editor.Cli -- --projects ~/Games "$@"; }
play --engine-packages ~/.gameengine/mcp/engine-packages project_create '{ "name": "MyGame" }'
play engine_reference '{ "topics": ["overview"] }'
play --project MyGame game_build
play --project MyGame --images ~/Games play_start '{ "steps": [{ "hold": ["Right"], "ticks": 60 }] }'
play --project MyGame tests_run
```

- **A game ends with its command**, so `play_step` finds no running game. Give `play_start` all the steps, or continue where the last one stopped by adding `"recording": "last"`.
- **Screenshots are files.** The answer names each one under `images`. Without `--images` they go to the temporary folder.
- **To see the commands**, use `play operations`, and `play operations play_start` for the arguments of one.
- A command that was refused prints an `error` that says what to do.

## 3. Make a game

Give the agent an idea in a sentence or a paragraph. [This request](https://joshuapeddle.com/GameEngine/moth-light.md) worked with two different assistants.

If you are the agent, this order works well:

1. **`doctor`** once. It tries out what this machine can do and says how to fix each gap.
2. **`project_create`** with a name such as `MothLight`. You get a small working game to change: the scene in `src/MothLight/MainScene.cs`, the level in `src/MothLight/levels/level1.json`, the pictures in `src/MothLight/assets.json`, and passing tests in `tests`.
3. **`engine_reference`** with `["overview", "input", "physics", "testing"]`. Ask for all the topics and type names you need in one call. The overview has a complete example scene.
4. **`files_write`** and **`files_edit`** for scenes, **`level_edit`** for levels, **`asset_add`** for pictures and sounds. You can draw: `pixels` is pixel art as text, `shapes` is vector drawing, `tones` is a sound effect.
5. **`game_build`**. Errors come back with file, line and column.
6. **`play_start`**, then **`play_step`** with scripted input. Look at the screenshot every time. Play until you lose and until you win.
7. **`tests_run`** with tests for the rules of the game.
8. **`release_check`**, then **`release_build`** with a platform. The package is in the project's `artifacts` folder.

At the end, tell the person what you could not check. You cannot hear sounds or run the finished package.

**Your games are yours**, to share or to sell. A finished game contains this engine and other people's free code, and their licences ask you to pass their texts on with it, in the package or on a screen in the game. These are [the engine's licence](https://github.com/JoshuaPeddle/GameEngine/blob/master/LICENSE) and the ones named in [the list of notices](https://github.com/JoshuaPeddle/GameEngine/blob/master/THIRD-PARTY-NOTICES.md). The tools do not add them for you yet.

## What it can and cannot do

**An agent can** make a new project, write scenes in C# and levels in JSON, draw pixel art and vector pictures, make simple sound effects, play the game with scripted input, look at screenshots, read the game's state, write and run tests, undo any change, and build packages for the desktop, the browser and Android.

**It cannot, today:**

- **Make 3D games.** The tools are for 2D only. A separate set of 3D tools is planned and does not exist yet.
- **Promise an iPhone build.** Every project has an iOS version, but no iPhone build has been proven yet.
- **Hear.** An agent can check that a sound was played, not what it sounds like.
- **Give a Mac or Linux game sound on its own.** Players need a separate library, SDL2_mixer. Without it the game runs silently.
- **Change the title or icon of the desktop window.** The app's own icon can be changed.
- **Publish.** Nothing is ever uploaded. Store accounts and signing certificates are yours to arrange.

**Not tested by anyone yet:** running the Windows packages, installing the Android packages on a phone, and running the tools on Windows.

## What it may touch

**Whoever can call these tools can run code as the user who started the server.** They compile and run C#. This is not a sandbox. To contain an agent, run the server in a container.

Within that:

- A path you give is always inside the open project. Paths that lead outside are refused, including through links. Pictures and sounds can also come from the games folder, or from a folder the server was started with `--import-from`.
- Git's own files and files that look like keys or passwords are refused.
- Every change to a project's files can be undone, and `history` lists them.
- Nothing is uploaded. The network is used to download packages from nuget.org.

## Mistakes and recovery

### The command is not found

The client could not find `dotnet`. Desktop apps often have a shorter `PATH` than your shell. Run `which dotnet` and give the client that full path.

### The client says the server failed to start or timed out

Run the same command in a terminal with `--help` in place of the options. If that works, the options are wrong or the client gives up too soon.

| It prints | Do this |
|---|---|
| `--projects is needed: the folder that holds your games.` | Add `--projects` and a folder. |
| `... is too broad to be the projects folder.` | Choose a folder that holds only games, not your home folder or a disk. |
| `You must install or update .NET to run this application.` | Install the .NET 10 SDK. |
| `The application to execute does not exist` | The path to the program is wrong, or has a `~` that nothing expanded. Use the full path. |

In Codex, raise `startup_timeout_sec`. In Claude Code, start it with `MCP_TIMEOUT=60000 claude`.

### The tools do not appear

Start a new session. In Claude Code, `/mcp` shows the state of each server. In Codex, `codex mcp list` shows what is configured and `/mcp` what is active.

### An answer has a job id and no result

Work that takes long continues as a job. Call `job_wait` with the id, again if needed. Do not start the same build a second time.

### A change was refused because the file changed

Somebody or something else changed it since you read it. Call `files_read`, look at what is new, and make your change again. The other person's work is still there.

### A level or `assets.json` was refused

The message names the unknown property or type and what is allowed. Nothing was written. Fix that one thing and send it again.

### The game does nothing

Time only passes when you ask. `play_start` leaves the game paused at tick 0. Send `play_step` with `ticks`, and hold keys with `hold`. 60 ticks are one second, unless you gave another `tickRate`.

### Something moves in code but not on screen, or keys do nothing

`CMovement` needs an acceleration above zero for keys to move anything. A new entity cannot be found by a query until the next tick. Ask `engine_reference` for `input` and `physics`.

### It plays well for you and badly for a person

Agents tend to find one safe spot and stay there. Try the corners and edges on purpose, and check that something can reach the player everywhere.

### A finished game is silent

A new project does not switch sound on. For the desktop, set this in the desktop project's `Program.cs` before the game starts, with a reference to the `GameEngine.Audio.Sdl` package that is already in the project's `engine-packages` folder:

```csharp
GameEngine.Core.Systems.AudioBackends.Factory = GameEngine.Audio.Sdl.SdlAudioBackend.Create;
```

On a Mac or on Linux the player also needs the SDL2_mixer library, which is not in the package: `brew install sdl2_mixer`, or `libsdl2-mixer-2.0-0` on Debian and Ubuntu. This has not been tried on a clean machine. If a game stays silent on a Mac with Apple silicon, the library is in `/opt/homebrew/lib`, where a program may not look.

### Another Mac will not open the package

It is signed for local use only. On the other Mac, open it once and then allow it in System Settings, Privacy and Security. Removing that step needs a paid Apple developer account.

### Something went wrong several changes ago

`history` lists what was done, and `undo` takes back one change at a time.

## Remove it

1. Run `claude mcp remove gameengine --scope user` or `codex mcp remove gameengine`.
2. Delete `~/.gameengine` and the folder you cloned.
3. Delete the undo history and build output, unless you want to keep them. They are in `~/Library/Application Support/GameEngine/Editor` on a Mac and `~/.local/share/GameEngine/Editor` on Linux.

Your games stay in the games folder. They do not need the tools to build: each one carries its own copy of the engine.
