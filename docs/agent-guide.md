<!-- Generated from site/pages/agents.md. Change that file, then run: dotnet run site/build.cs -- write -->

# Agent guide

Unscripted is a free, MIT licensed 2D game engine with an MCP server. With its tools you can take a game from one sentence to a tested package without any other tool. This page is all you need to set it up. You may be a person or an agent: the steps are the same. **If you are an agent setting this up for someone,** tell them what you are about to install and where, do steps 1 and 2, and ask them to start a new session.

- Plain text of this page: https://raw.githubusercontent.com/JoshuaPeddle/UnscriptedEngine/master/docs/agent-guide.md
- Every tool with its arguments: https://raw.githubusercontent.com/JoshuaPeddle/UnscriptedEngine/master/docs/agent-tools.md

## What you need

- The **.NET 10 SDK**. Check with `dotnet --list-sdks`: one line has to start with `10.`. Get it from https://dotnet.microsoft.com/download/dotnet/10.0.
- **git**, to fetch the source.
- A folder for games, such as `~/Games`. It is made if it does not exist. It cannot be your home folder or a whole disk.
- A connection to nuget.org for the first build of a game.
- About 3.5 GB of disk space, measured with one game made and packaged for the desktop. 2 GB of it are .NET packages, which other projects share, and 0.8 GB are the source and its build. Packages for phones need more.
- macOS or Linux. Windows is meant to work and has not been tested.

You do not need a display, a graphics card, an account or an API key.

## 1. Install

The tool is **not on nuget.org yet**. Until it is, build it from source. This takes a few minutes. First get the source, then build the tool. The last line installs the package you just made, from that folder and from nowhere else:

```bash
git clone https://github.com/JoshuaPeddle/UnscriptedEngine.git
cd UnscriptedEngine
```

```bash
dotnet run site/build.cs -- records 0.1.0-trial
dotnet pack GameEngine.Editor.Mcp -c Release -p:Version=0.1.0-trial -o ~/.unscripted/feed
dotnet tool install --global UnscriptedEngine --version 0.1.0-trial --source ~/.unscripted/feed
```

To build a newer one later, use a new version number, such as `0.1.1-trial`, in all three places, and `dotnet tool update` in the last line. NuGet keeps what it has seen: with the old number, new games would get the old engine.

`unscripted --help` should now answer. If the shell cannot find it, see [the command is not found](agent-guide.md#the-command-is-not-found).

Then look at what your computer can do:

```bash
unscripted doctor
```

It says how to fix what is missing. A gap for Android or iOS does not matter for a desktop game. `unscripted prepare` fetches everything new games need, for work without a network later.

## 2. Connect your client

`unscripted setup --projects ~/Games` prints the entry for Claude Code, Codex and any other client, with your own full paths. `unscripted setup claude --write --projects ~/Games` adds it, and so does `codex` in place of `claude`. `--remove` in place of `--write` takes it out again. The rest of this part does the same by hand.

The server speaks MCP on its standard input and output. The client starts it. There is no port and nothing to keep running.

### Claude Code

```bash
claude mcp add unscripted --scope user -- unscripted mcp --projects ~/Games
claude mcp list
```

The list should show `unscripted` as connected. **Start a new session**: one that was already open may not see the tools until you run `/mcp` in it and reconnect. Tools appear with the prefix `mcp__unscripted__`, for example `mcp__unscripted__doctor`.

Claude Code asks before each new tool. To allow all of this server's tools for one session, start it with `claude --allowedTools "mcp__unscripted"`. Read [what it may touch](#what-it-may-touch) first.

### Codex

```bash
codex mcp add unscripted -- unscripted mcp --projects ~/Games
```

`codex mcp list` shows it as enabled, which does not prove that it starts. Then add one line by hand, `startup_timeout_sec = 30`, because the default of 10 seconds can be too short. The entry in `~/.codex/config.toml` then looks like this, with your own full paths:

```toml
[mcp_servers.unscripted]
command = "/Users/you/.dotnet/tools/unscripted"
args = ["mcp", "--projects", "/Users/you/Games"]
startup_timeout_sec = 30
```

Codex ends a tool call after 60 seconds unless `tool_timeout_sec` says otherwise. The server answers within about 45 seconds and hands longer work to `job_wait`, so the default is enough as long as you do not ask for a longer `waitSeconds`.

### Any other client

See [your own or your company's assistant](#your-own-or-your-companys-assistant).

### No MCP client

Every tool is also a command that takes JSON and prints JSON. This makes a game, reads the engine's overview, checks the game, plays one second of it and runs its tests:

```bash
unscripted project_create '{ "name": "MyGame" }' --projects ~/Games
unscripted engine_reference '{ "topics": ["overview"] }' --projects ~/Games
unscripted game_build --projects ~/Games --project MyGame
unscripted play_start '{ "steps": [{ "hold": ["Right"], "ticks": 60 }] }' --projects ~/Games --project MyGame --images ~/Games
unscripted tests_run --projects ~/Games --project MyGame
```

- **A game ends with its command**, so `play_step` finds no running game. Give `play_start` all the steps, or continue where the last one stopped by adding `"recording": "last"`.
- **Screenshots are files.** The answer names each one under `images`. Without `--images` they go to the temporary folder.
- **To see the commands**, use `unscripted operations`, and `unscripted operations play_start` for the arguments of one.
- A command that was refused prints an `error` that says what to do.

## Your own or your company's assistant

Any assistant works that can start a program on your computer and speak MCP with it over standard input and output. It needs one entry in its settings. This prints the entry with your own paths:

```bash
unscripted setup json --projects ~/Games
```

On a Mac. On Linux the paths begin with `/home/you` in place of `/Users/you`:

```json
{
  "mcpServers": {
    "unscripted": {
      "command": "/Users/you/.dotnet/tools/unscripted",
      "args": ["mcp", "--projects", "/Users/you/Games"]
    }
  }
}
```

On Windows, where nobody has tried it yet:

```json
{
  "mcpServers": {
    "unscripted": {
      "command": "C:\\Users\\you\\.dotnet\\tools\\unscripted.exe",
      "args": ["mcp", "--projects", "C:\\Users\\you\\Games"]
    }
  }
}
```

### Where does the entry go?

In the file where the assistant keeps its MCP servers. Ask the assistant itself: "In which file do you keep your MCP servers, and what does an entry look like?" Or search its help for "MCP". If you know the file, this puts the entry into it, or makes the file if there is none yet, and then starts the server from what the file says:

```bash
unscripted setup json --write <file> --projects ~/Games
unscripted doctor --config <file>
```

Comments, other servers and everything else outside this entry stay as they are. Running `--write` again keeps what you added to the entry by hand, the server's own options included: it changes only where the program is, and the games folder if you give `--projects`, and it lists what it changed. `--replace` writes the entry anew. The file as it was before the first change stays beside it, with `.before` at the end of its name. `setup json --remove <file>` takes the entry out again. A file that cannot be changed safely is left alone, and the entry is printed for you to paste.

### The file looks different

- **Another outer key.** Most files say `mcpServers`. Some say `servers`. Use the one that is already there, and put only the inner part, from `"unscripted"` on, into it. `setup json --write` finds `servers` by itself when the file already keeps such entries there. For any other word, add `--key <word>`.
- **Other names inside.** Some want `"type": "stdio"` in the entry as well, or the command and its arguments in one list. Copy the shape of an entry that works.
- **No file, only a form.** Enter the command and each argument by itself: `mcp`, `--projects`, and the folder.

### It does not start

`unscripted doctor --config <file>` starts the server exactly as the file says, and names what is wrong. Most often it is the path.

Use complete paths. The assistant starts the program without a shell, so `~`, `$HOME` and `%USERPROFILE%` mean nothing there. `which unscripted` on a Mac or on Linux, and `where unscripted` on Windows, print the path. In JSON every backslash is written twice. If `unscripted doctor` works in a terminal and the assistant still fails, it probably cannot find `dotnet`: give the entry an `env` with a `PATH` that holds the folder `which dotnet` names, if your assistant allows that.

### How long may a call take?

Allow at least 60 seconds. A call answers within about 45 seconds. Longer work goes on as a job, and the assistant asks for its result with `job_wait`. Only a call with a larger `waitSeconds` takes longer, up to 300 seconds; 330 covers that. The setting has a different name in every assistant, such as `timeout`, `timeoutSeconds` or `tool_timeout_sec`, and some count in milliseconds. Leave it out if you do not know its name. If you know it, let the tool write it: `setup json --write <file> --timeout-key <name>` adds 330, or 330000 when the name ends in `ms`. If your assistant counts in milliseconds under another name, correct the number yourself.

### Each tool has to be allowed by name

Then the entry alone is not enough: the assistant starts the server and refuses every tool. Look at another entry in the file, or at its comments, for the field that holds the names, and add it to this entry by hand after `--write`.

These are all 29. `unscripted setup names` prints them too, one to a line and in one line with commas. Some assistants put the server's name in front, such as `unscripted__doctor`. If the other entries in the file do not, leave it out. If they do, `setup names --prefix unscripted__` prints them that way.

```json
[
  "project_create", "project_open", "project_inspect", "project_configure", "engine_reference",
  "doctor", "files_find", "files_read", "files_write", "files_edit",
  "files_delete", "files_move", "level_read", "level_edit", "assets_list",
  "asset_add", "game_build", "play_start", "play_step", "play_save",
  "play_stop", "tests_run", "job_wait", "job_cancel", "release_check",
  "release_build", "history", "undo", "redo"
]
```

These only read, so they are the ones to allow without a question:

```json
[
  "project_inspect", "engine_reference", "doctor", "files_find", "files_read",
  "level_read", "assets_list", "job_wait", "release_check", "history"
]
```

### It allows only a few tools

Then try these 18. They are a suggestion, chosen from what assistants used in ten games. We have not tested whether they are enough by themselves. Keep `job_wait` in any set: without it, the result of a long build cannot be collected.

```json
[
  "doctor", "project_create", "project_open", "engine_reference", "files_find",
  "files_read", "files_write", "files_edit", "files_delete", "level_edit",
  "asset_add", "game_build", "play_start", "play_step", "tests_run",
  "job_wait", "release_build", "undo"
]
```

### It cannot see pictures

The game's state comes as text with every answer, and pictures are described in words too. So an assistant can make a game without seeing it, and cannot judge how it looks. Look at the game yourself. `"screenshot": false` in `play_start` and `play_step` leaves pictures out.

### Its answers may only be short

One answer has at most 60,000 characters, and usually far fewer. If that is too many for your assistant, it can ask for less: `lines` in `files_read`, `limit` in `level_read`, `view` in `play_start` and `play_step`, and one topic at a time in `engine_reference`. `view` also takes `imageSize`, for smaller pictures.

### It runs on another computer

The tools have to be installed where the games are made. An assistant that can start `ssh` can start them there. The entry is the same, with `ssh` as the command. The address here is made up:

```json
{
  "mcpServers": {
    "unscripted": {
      "command": "ssh",
      "args": ["-T", "you@games.example.com", "/home/you/.dotnet/tools/unscripted", "mcp", "--projects", "/home/you/Games"]
    }
  }
}
```

Signing in has to work with a key and without a question, and the other computer must not print a greeting. Nobody has tried this yet. Whoever can use that entry can run code on the other computer. `setup json --write` on this computer leaves such an entry as it is and says so.

### It has no MCP at all

If it can run commands, it can do everything from [the command line](#no-mcp-client). If it can only talk, it cannot make a game with these tools.

### Check that it works

First without the assistant. This reads the entry from the file, starts the server as it says, lists the tools and makes one harmless call:

```bash
unscripted doctor --config <file>
```

Four lines that begin with `ok` are right: `entry`, `start`, `tools` and `call`. A line that begins with `missing` says what to change. **This does not check your assistant's own rules**, such as a list of allowed tools or a time limit that is too short.

Then with the assistant. Restart it, or start a new session, whichever makes it read its settings again. First ask "Which unscripted tools do you have?" It should name 29, or as many as you allowed. Then ask:

> Use the unscripted tools. Run doctor. Then look up the topic "overview" with engine_reference and tell me in two sentences what a scene does. Do not make anything yet.

**A good answer** says how many checks found a gap and names it, for example a missing part for iOS, and says that creating, playing and testing work. Then it says that a scene builds its entities in `Initialize` and reacts in `Update`. Nothing in your games folder has changed.

**If it says that it has no such tools,** it did not read the entry, or does not allow the tools: start it again, and check the file it reads and its list of allowed tools. **If it answers in general words about games,** it did not call the tools: ask which tools it has. **If it reports an error,** look it up under [mistakes and recovery](#mistakes-and-recovery).

## 3. Make a game

Give the agent an idea in a sentence or a paragraph. [This request](moth-light.md) worked with two different assistants.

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

**Your games are yours**, to share or to sell. A finished game contains this engine and other people's free code, and their licences ask you to pass their texts on with it. Packages for the desktop and the browser already carry them. For a phone, the tools put them beside the package, and showing them on a screen in the game is up to you. [What is in there](https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/THIRD-PARTY-NOTICES.md).

## What it can and cannot do

**An agent can** make a new project, write scenes in C# and levels in JSON, draw pixel art and vector pictures, make simple sound effects, play the game with scripted input, look at screenshots, read the game's state, write and run tests, undo any change, and build packages for the desktop, the browser and Android.

**It cannot, today:**

- **Make 3D games.** The tools are for 2D only. A separate set of 3D tools is planned and does not exist yet.
- **Promise an iPhone build.** Every project has an iOS version, but no iPhone build has been proven yet.
- **Hear.** New games play sound on every platform. An agent can check that a sound was played, not what it sounds like, so listen to it yourself.
- **Publish.** Nothing is ever uploaded. Store accounts and signing certificates are yours to arrange.

**Not tested by anyone yet:** listening to the sound of a finished package, running the Windows packages, installing the Android packages on a phone, and running the tools on Windows.

## What it may touch

**Whoever can call these tools can run code as the user who started the server.** They compile and run C#. This is not a sandbox. To contain an agent, run the server in a container.

Within that:

- A path you give is always inside the open project. Paths that lead outside are refused, including through links. Pictures and sounds can also come from the games folder, or from a folder the server was started with `--import-from`.
- Git's own files and files that look like keys or passwords are refused.
- A game that is played or tested saves in a folder of its own, not in the player's. That holds for the usual folders of a person; a game can still write to a full path it names itself, or to a folder of the computer such as `/Applications`. On Windows that is not possible, so the first time for each project it is refused until you agree to the real one.
- Every change to a project's files can be undone, and `history` lists them.
- Nothing is uploaded. The network is used to download packages from nuget.org.

## Mistakes and recovery

### The command is not found

`dotnet tool install --global` puts commands in `~/.dotnet/tools`, or `%USERPROFILE%\.dotnet\tools` on Windows. A shell that was already open, and most desktop apps, do not look there. Open a new shell, and give the client the full path, such as `/Users/you/.dotnet/tools/unscripted`. The server itself needs to find `dotnet`: `unscripted doctor` says so when it cannot.

### The client says the server failed to start or timed out

Run the same command in a terminal with `--help` in place of the options. If that works, the options are wrong or the client gives up too soon.

| It prints | Do this |
|---|---|
| `--projects is needed: the folder that holds your games.` | Add `--projects` and a folder. |
| `... is too broad to be the projects folder.` | Choose a folder that holds only games, not your home folder or a disk. |
| `You must install or update .NET to run this application.` | Install the .NET 10 SDK. |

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

A new game has sound on every platform. A game made with an early version of these tools may not: ask for a new project and compare its `Program.cs`. On ARM Linux the player needs the system's SDL2 library. A browser plays sound only after the first click or key.

### Another Mac will not open the package

It is signed for local use only. On the other Mac, open it once and then allow it in System Settings, Privacy and Security. Removing that step needs a paid Apple developer account.

### Something went wrong several changes ago

`history` lists what was done, and `undo` takes back one change at a time.

## Update it

`dotnet tool update` changes the tool and none of your games: each one keeps the engine it was made with. `project_open` says when the two differ, and `project_configure` with `updateEngine` moves the game. `undo` takes that back.

## Remove it

1. Run `unscripted setup claude --remove`, or `codex` in place of `claude`. For any other assistant, `unscripted setup json --remove <file>`.
2. Run `dotnet tool uninstall --global UnscriptedEngine`.
3. Delete the undo history and build output, unless you want to keep them. They are in `~/Library/Application Support/GameEngine/Editor` on a Mac and `~/.local/share/GameEngine/Editor` on Linux. Delete `~/.unscripted` and the folder you cloned. The next two are easily forgotten.
4. Delete the copy of your assistant's settings from before the first change, if you do not need it. It lies beside them and ends in `.before`.
5. NuGet keeps the packages it fetched in `~/.nuget/packages`, about 2 GB, for all .NET projects on the computer. To remove only the engine, delete the folders there that are named like the files in a game's `engine-packages` folder. If you have no other .NET projects, `dotnet nuget locals all --clear` empties it.

Your games stay in the games folder. They do not need the tool to build: each one carries its own copy of the engine.
