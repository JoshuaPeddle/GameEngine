# The editor for agents

An agent can take a 2D game from an idea to a tested, playable build through the editor's own
operations, offered over the Model Context Protocol (MCP). A person can watch the same project
in the normal editor while it happens, or read afterwards what was done.

## Set it up

One program holds everything: the server, the same operations as commands, the engine as NuGet
packages for the games it makes, and the play worker. It needs the .NET 10 SDK and nothing else.

The [agent guide](agent-guide.md) installs it from nuget.org. To use one with changes of your own, install it
from a checkout:

```bash
PACKAGE=$(jq -r .packageId site/product.json)
TOOL=$(jq -r .command site/product.json)
dotnet run site/build.cs -- records 0.2.0-trial
dotnet pack GameEngine.Editor.Mcp -c Release -p:Version=0.2.0-trial -o ~/.gameengine/feed
dotnet tool install --global $PACKAGE --version 0.2.0-trial --source ~/.gameengine/feed
```

`$TOOL` stands for the installed command wherever it is used below. Its name and that of the package are in
[`site/product.json`](../site/product.json) and nowhere else.

Then let it say what your client needs, or do it:

```bash
$TOOL setup --projects ~/Games           # prints an entry for Claude Code, Codex and any other client
$TOOL setup claude --write               # has the client's own command add it
$TOOL doctor                             # what this machine can build, and how to fix what is missing
$TOOL prepare                            # fetches what new games need, to make them without a network later
```

| Command | What it does |
|---|---|
| `mcp --projects <folder>` | The server, on stdin and stdout |
| `setup [claude \| codex \| json]` | Prints an entry. `--write` adds it and `--remove` takes it out again. In a file (`setup json --write <file>`) nothing else is touched, comments included, and a copy from before the first change stays beside it |
| `doctor`, `prepare` | As above |
| `<operation> [JSON]` | One of the server's tools as a command; see [Without MCP](#without-mcp) |
| `--list-tools`, `--version`, `--help` | |

Without installing anything, once:

```bash
dotnet tool exec $PACKAGE@0.2.0-trial --source ~/.gameengine/feed --yes -- mcp --projects ~/Games
```

**Updates.** `dotnet tool update` changes the program and no game. A game keeps the engine it was made
with, in its `engine-packages` folder. `project_open` says when the two differ, and
`project_configure` with `updateEngine` moves the game, in one step that `undo` takes back. New games get
the engine of the installed version. A game builds, tests and packages with whatever engine it has.
Playing it here needs an engine from 29 December 2026 or newer; `play_start` says so when a game's is
older, and how to move it. `project_create` warns when NuGet has kept another build under the version
number of the installed one, because it would use that.

**A folder in place of a tool** works as before: `dotnet publish GameEngine.Editor.Mcp -c Release -o
~/.gameengine/mcp`, and `dotnet ~/.gameengine/mcp/GameEngine.Editor.Mcp.dll` where the examples say
`$TOOL`.

**Claude Code**

```bash
claude mcp add $TOOL --scope user -- $TOOL mcp --projects ~/Games
```

**Codex**

```bash
codex mcp add $TOOL -- $TOOL mcp --projects ~/Games
```

**Any other client.** Most read a JSON file with an `mcpServers` object. Paths have to be complete: such
a client starts the server without a shell, so `~` and variables are not filled in for the command.

```json
{
  "mcpServers": {
    "$TOOL": {
      "command": "/Users/you/.dotnet/tools/$TOOL",
      "args": ["mcp", "--projects", "/Users/you/Games"]
    }
  }
}
```

`$TOOL setup json` prints this with the paths of the machine it runs on. `setup json --write <file>` puts
it into the client's file, and `--remove <file>` takes it out again. Only that entry is touched: comments,
entries that are switched off, order and spacing stay as they are, and a copy from before the first change
stays beside the file. Doing it again changes only the command, its arguments and the time limit if one is
asked for; what you added to the entry yourself stays. A file whose layout leaves any doubt is not changed; the command then prints what
belongs in it. Servers are looked for under `mcpServers`, or `servers` when the file uses that; `--key <name>`
names another place. `--timeout-key <name>` adds the time limit under the name the client has for it.

`$TOOL doctor --config <file>` tries it out: it reads the entry back, starts the server with exactly the
command, arguments, folder and variables in it, and makes one call. When that works and the client still
does not, the cause is in the client.

From a source checkout, without publishing first, use these two instead. The first start builds, which
takes a minute, and new games need the engine packages, which `doctor` reports on:

```json
      "command": "dotnet",
      "args": ["run", "--project", "/Users/you/GameEngine/GameEngine.Editor.Mcp", "-c", "Release", "--",
               "mcp", "--projects", "/Users/you/Games"],
```

What a client has to be able to do, and what helps:

- **Call tools and read text.** That is all. The server offers no resources or prompts, asks the client for
  nothing, and puts everything it says into the text of an answer. Pictures come beside it, for those who
  can see them, and the text says what is in them.
- **Allow each tool by name.** `$TOOL setup names` prints the names, one per line and then joined by commas.
  `--prefix gameengine__` puts in front what some clients add. The names are stable.
- **Everything is an argument.** No environment variable is needed; `--help` lists the options.
- **Its own time limit.** A call answers within 45 seconds unless it is told to wait longer. Longer work goes
  on as a job, and `job_wait` collects it, also in a later session once it has finished. A client that is cut
  off in the middle leaves a project that says, the next time it is opened, whether it still compiles and
  which change stopped it.
- **A limit on the number of tools.** There are 29. One session with every feature uses about 20 of them.

Ask the agent to run `doctor` first: it tries out what this machine can do and says how to fix gaps.

How well a client gets on with the tools can be measured: `tools/client-trial` gives any of them the same
five games to make, records what is said, and counts what was refused.

### Without MCP

```bash
$TOOL play_start '{ "steps": [{ "ticks": 60 }] }' --projects ~/Games --project MyGame
```

Every operation is also a command: JSON in, one JSON object out, images saved as files.
`operations` lists them and `operations level_edit` shows one's arguments. Each command is a session
of its own and waits until its work is done; a game continues with `"recording": "last"`.

## Shape

```
 an MCP client          a script, CI          the editor window
      |                      |                       |
      +----------------------+                       |
                 |                                   |
       GameEngine.Editor.Mcp                 GameEngine.Editor
                 |                                   |
                 +-----------+-----------------------+
                             |
              GameEngine.Editor.Operations        every operation, no UI
                             |
     project files  +  state folder (undo, activity, jobs)
                             |
              GameEngine.Editor.PlayWorker        one process per running game
```

- **`GameEngine.Editor.Operations`** holds every operation, its description, its argument schema
  and its effects. `OperationCatalog` lists them. A client adds nothing but its own way of
  offering them, so an operation added there reaches all of them.
- **`GameEngine.Editor.Mcp`** is the one program people install. It offers that catalogue over MCP and as
  commands, and is packed as a .NET tool, one package of 7 to 10 MB for each platform. The editor window
  is not in it: Avalonia and its native parts would more than double that, for something a machine
  without a screen cannot use.
- **`GameEngine.Editor.PlayWorker`** runs game code. It is a separate process because scene code
  can loop forever, exhaust memory or call `Environment.Exit`, and .NET has no safe way to stop
  a thread. It also ends the question of leaked load contexts: a game's assemblies go when its
  process does.

### Decisions

| Question | Decision | Why |
|---|---|---|
| Headless, or attached to a running editor? | Headless. The editor watches the project's files. | An agent's work must not depend on a window being open, and most environments have none. |
| How does the editor follow along? | It polls the files and the activity log three times a second. | No socket to protect, no protocol between two versions, and it works for changes from git or another tool too. File notifications are unreliable in containers and on network drives. |
| Transport | stdio only | The client owns the process, nothing listens, and the MCP security guidance recommends it for local servers. |
| SDK | `ModelContextProtocol.Core` 2.5.0, the official C# SDK | The hosting package adds dependency injection this server has no use for. |
| How is a game compiled? | `dotnet build`, the way it ships | About a second for a game library. A second in-process Roslyn path would be faster by a fraction of that and could disagree about analyzers, restored packages and copied content. |
| Which engine runs the scene? | The one the game references | The worker resolves the game's own packages. A preview on the editor's copy would hide a version difference until release. |
| Where does state live? | In files, outside the project | Undo, activity and results survive a killed session and never reach version control. |
| Text or structured results? | JSON text, images as image blocks | Every client shows text. Sending the same data twice costs every caller tokens. |

**Approvals and workflow belong to the client.** This is Josh's decision. The server has no
confirmation steps, "are you sure" parameters or prescribed order of work, and the editor has no
prompt box and no controls for pausing or approving an agent: people drive and stop the agent
from Claude Code, Codex or whatever they use. What the server owes the client in return is
accuracy, so that it can decide well:

- annotations for read-only, destructive, idempotent and open-world behaviour,
- separate tools for actions with different consequences, so each can be allowed or denied by
  name; a public release is never a side effect or a mode of something else,
- results that say exactly what changed or was sent, and where.

## Trust model

The server compiles and runs C#. **Whoever can call it can run code as the user who started it**,
exactly like an agent with a shell. It is not a sandbox. To contain an agent, run the server in
a container (see below).

Within that, what callers ask for directly is confined:

- Every path is relative to the open project. `..`, absolute paths, drive letters, alternate
  streams and symbolic links that lead outside are refused; the check follows every link first and
  judges the real location. It is one function, `RealPath`, which arguments, recordings, asset
  manifests, levels and the running game's own file access all go through.
- A project may come from anyone, so opening or inspecting one shows nothing from outside it and
  runs nothing in it. Building and playing it does run it.
- The projects folder cannot be a disk or a home folder.
- Git's own files are off limits, because a hook written there would run silently, on this machine,
  the next time anyone uses git. Workflows under `.github` are ordinary project files: they show up
  in a diff and run on GitHub, and only after someone pushes them.
- Keys and credentials (`.p8`, `.jks`, `.env` and similar) are never read, written or listed.
- Builds, tests and running games see only environment variables from a short list of harmless ones
  (`ProcessRunner.Allowed`): where the SDKs and folders are, the language, and a proxy whose address
  holds no password. `--pass-environment NAME` adds one for a game that needs it.
- The state folder holds copies of project files, so it is created for its owner alone, and one that
  others can write to is refused.
- Every program the server starts ends with it, even when it is killed: each runs under a small
  supervisor that notices the closed pipe and ends its whole process group. On Windows it ends the
  process tree instead, which has not been tested. The C# compiler server of the .NET SDK may already
  be running for other builds on the machine; one that this server did not start is left alone.
- Nothing listens on the network. The server itself makes one kind of request, `doctor`'s check
  that nuget.org answers. `dotnet` restores packages from there.
- A new project's `nuget.config` clears inherited feeds and maps `GameEngine.*` to the packages in
  the project, so a package published by someone else under one of those names is never used.

The engine's own compiler warnings ([20-analyzer.md](20-analyzer.md)) come back with their rule, file,
line and fix in the results of `game_build`, `play_start` and `tests_run`. The compiler says each one
only in the build that compiles the file, so the last ones are kept and repeated until the code changes.

## When a person and an agent change the same thing

Files on disk are the only truth, and nobody's work is replaced silently.

- Every write is atomic. The server remembers the revision of each file as the agent last saw it;
  if the file has changed since, nothing is written and the agent is told to read it again.
- The editor updates an open level or source file in place when it has no unsaved edits,
  highlights what is new for a few seconds, and keeps the selection. The change goes on the
  editor's undo stack, so the normal Undo takes it back.
- With unsaved edits, nothing on screen is touched. A notice offers *Take that version* or
  *Keep mine*, and saving is refused until one is chosen. That goes for levels, code, and the
  textures, animations and sounds together, where keeping yours also keeps what the agent added.
- Both sides look at a file and replace it under the same lock.
- Replacing or deleting a file, and editing entities by number, needs the file to be as the agent
  last saw it.
- Saves made in the editor appear in the agent's `history`.
- The *Assistant* pane along the bottom of the editor shows the latest step and the list of all of
  them, with the files each one touched. Selecting a step and pressing Enter goes to what it changed.
  *Undo latest step* takes back the newest change made through these operations, under the same lock
  and with the same refusal as `undo` below, and writes that to the history.
- *Follow changes*, off by default, brings whatever was just changed to the front. When the agent
  plays its game, the editor shows the picture the agent got. It does not run the agent's scene: a
  scene can hang or end its process, and the editor holds the person's unsaved work.
- The server's `undo` refuses if the file was changed since by anything else, and can then be told
  to leave that change alone and go on to the one before it.

## Tools

Names, arguments and descriptions come from the code; this is the map.

| Task | Tools |
|---|---|
| Projects | `project_create`, `project_open`, `project_inspect`, `project_configure` |
| Knowing things | `engine_reference`, `doctor` |
| Files | `files_find`, `files_read`, `files_write`, `files_edit`, `files_move`, `files_delete` |
| Levels | `level_read`, `level_edit` |
| Pictures and sounds | `assets_list`, `asset_add` |
| Building and playing | `game_build`, `play_start`, `play_step`, `play_save`, `play_stop`, `tests_run` |
| Shipping | `release_check`, `release_build` |
| Long work | `job_wait`, `job_cancel` |
| History | `history`, `undo`, `redo` |

- **Errors say what was allowed**, in the style of the engine's own formats: unknown names come
  with the known ones and a suggestion. Level files and `assets.json` are checked by the engine's
  parsers before they are written.
- **Time only passes in steps.** A game starts paused at tick 0 and runs at a fixed rate, so the
  same steps give the same state; `stateHash` makes that checkable. A scene with
  `public int Seed { get; set; }` receives the seed. `play_save` keeps a session as a file that
  `play_start` can repeat and compare.
- **Long work becomes a job.** A call waits up to 45 seconds and then returns an id. That is
  shorter than Codex's default limit of 60 seconds for one call.
- **Limits**: 60 seconds and 36,000 ticks for one play call, 2 GB for a running game, 10 minutes
  for a build and 40 for a release package, 30,000 characters for one piece of a file, 4 screenshots a call and one of how it ends.

### Pictures and sounds

`asset_add` takes one of six sources, writes the file and names it in `assets.json`:

- `file`: from the project, the projects folder or an `--import-from` folder
- `base64`: from the conversation, up to 5 MB
- `pixels`: pixel art as rows of characters with a palette, one list of rows per frame
- `shapes`: rectangles, ellipses, polygons, SVG paths and text
- `tones`: sound effects from simple waves
- `generate`: an image from ComfyUI at `GAMEENGINE_COMFYUI_URL`, with the client the editor
  already uses. If nothing answers there, it says so at once and names the alternatives. This was
  tested against a stand-in server, not a real ComfyUI.

- Names that differ only in case are the same name, on every platform, so a project behaves the
  same on a Mac, on Windows and on Linux. Replacing keeps the file and the name the game already
  uses, and one `undo` brings the old file back.
- A file is opened in full before it is taken. One that is cut off, damaged, compressed in a way
  not every platform plays, or larger than a phone can hold is refused with the reason.
- `asset-sources.json`, beside `assets.json`, records where each one came from: drawn here, made
  from tones, generated with its prompt, checkpoint and seed, or imported from a file, with the
  `credit` that names its author and licence. `release_check` lists imported files without one.

### Release packages

`release_build` writes to the project's `artifacts` folder, which git ignores, and uploads nothing.

| Platform | Package | Checked on this machine |
|---|---|---|
| Desktop | A Mac app in a `.zip`, a Windows `.zip`, a Linux `.tar.gz`; .NET included | The Mac app starts, and its signature survives any unpacker. The Windows one was built and not run. CI unpacks the Linux one. |
| Browser | A `.zip` for any web host or itch.io | Played in a browser, served from a subfolder |
| Android | `.apk`, or `.aab` for Google Play | Built and signed with a throwaway key, with the right name, version and icon. Not installed on a device. |
| iOS | `.ipa` when signed, a simulator app otherwise | Not built: the iOS workload here needs Xcode 26.6 and this Mac has 27.2, which `doctor` reports |

Without a signing key an Android package gets a debug key, which installs on a phone and which
Google Play refuses. To sign, the user makes a file in the form of Google's `keystore.properties`,
outside the projects folder, runs `chmod 600` on it, and starts the server with `--signing-file` and
its path. `release_build` then takes the file's name, such as `"androidSigning": "upload"`:

```properties
storeFile=upload.keystore
storePassword=...
keyAlias=upload
keyPassword=...
```

- The key is looked up before the build, so a wrong password, a wrong alias or a key that has run out
  is reported in a second, in plain words. A key that ends before 22 October 2033, which is too early
  for Google Play, still signs, and the answer says so.
- Signing is a separate step after the build. Passwords are read from the file for that step only, and
  are in no environment while a project is being built.
- **A build can still get at them.** It runs with your rights, so it can read what you can read, the
  signing file included. Build a project you do not trust in the container (`mcp.Dockerfile`), with no
  keys in it.
- `signing` in the answer is read back from the finished file. A package that does not carry the
  key that was asked for is not kept.
- Should a password turn up in an answer, an error, the activity log or a stored job result all the
  same, it is masked. A build that disguises one gets past that.

A release build works in the session's own folder and adds nothing to the project but the package. It
starts from nothing each time, so the second one takes as long as the first.

### What the editor can do, and with what

| In the editor | Tool |
|---|---|
| New Game, Open, recent projects | `project_create`, `project_open` |
| Save Project | not needed; every change is written at once |
| Import a texture, define an animation | `asset_add` |
| Rename or remove one | `files_edit` on `assets.json`, `files_delete` |
| Generate an image | `asset_add` with `generate` |
| Load, save and preview a level | `level_read`, `level_edit`, `play_start` with a level |
| Add, remove, rename and place entities | `level_edit` |
| Add, remove and edit components | `level_edit` |
| Undo, redo | `undo`, `redo` |
| Reload scenes, see compile errors | `game_build` |
| Run a scene, pause it, click an entity to inspect it | `play_start`, `play_step` |
| Edit and save scene code | `files_read`, `files_edit`, `files_write` |

Beyond the editor: project settings for every platform, tests, scripted input, recordings,
performance figures, the engine reference and the machine check.

## Environments

| | What it needs | What was tested |
|---|---|---|
| 1. Locked-down sandbox | `mcp.Dockerfile` builds an image whose package cache is already filled. No display, GPU or network after that. | Every test of `GameEngine.Editor.Mcp.Tests`, in that image with `--network none`: a new game made, built, played, screenshotted and tested. CI runs it on every pull request. |
| 2. Cloud machine, several agents | One server per agent. Sessions share nothing but files: separate build output, a lock for each project's build and one for its files. | The end-to-end tests run on Linux in CI. Two servers playing and writing to one project at once is one of them. |
| 3. Local, with the editor open | Open the same project in the editor. | The editor's tests run a real session beside an open project, including conflicts both ways. The window was watched offscreen while a client worked. |
| 4. No display, perhaps a phone | Nothing more. Screenshots come back in the conversation, and `history` says what was done in plain sentences. | The same end-to-end tests, which never open a window. Following from a phone depends on the client and was not tested. |
| 5. Computer use | Controls have accessible names. | A test checks the names in the level editor. An agent driving the window by screen was not tested. |

The server is written to run on Windows, and nothing has been tested there.

If a sandbox also forbids sockets on 127.0.0.1, `tests_run` cannot work, because `dotnet test`
talks to its own test process over one; `doctor` reports that. Everything else uses pipes.

A build this machine cannot do is refused with the reason and what to do instead. For iOS on
Linux that is the publish workflow every new project has, on a macOS runner.

## A game made with it

Twice, a Claude Code client (Sonnet) got one paragraph describing a small phone game and nothing
else: every built-in tool was off, so the only way to do anything was this server, with the pull
requests stacked on it. Both times it ended with a finished game, its own art and sounds, an icon,
passing tests and a desktop package that starts. It looked at its own screenshots and changed what
it disliked, and its tests found real mistakes in its rules.

| | First run | Second run |
|---|---|---|
| Result | 18 tests, a Mac package | 28 tests, Mac and Windows packages |
| Calls that failed | 1 refused, 1 timed out, 1 lost by the client itself | 2 refused |
| Time and cost | 21 minutes, $0.91 | 19 minutes, $0.99 |

Much of the time went on waiting for other builds on the same machine. Where the first run got
stuck, and what changed:

- It looked up nine engine types in nine calls. `engine_reference` takes several at once.
- It had to send a whole file twice, because it had read the file and not repeated its revision.
  The server now remembers what a session has read.
- It could not see that `ParticleOptions` has required members, or that `PointerEvent` is nested in
  `Pointer`. The reference shows both.
- The second run was slowed by two things the reference had wrong or missing: how a scaled animation
  measures its strip, and that a restarted scene waits to be drawn. Both are corrected.

Playing a package by hand before these runs found one more: a shipped game shows an FPS counter, and
the preview hid it. It no longer does, and `release_check` warns about it.

What a client still cannot do, and says so: hear the sounds, or run the finished package. The desktop
window's title and icon, which every client asked for, now follow `project_configure`.

## Next: a second server for 3D

3D will have tools of its own, and they should not crowd the 2D ones: many clients load a server's tools
only when they are wanted, and some take only so many. So the same installed program will offer a second
server, `mcp-3d`, beside `mcp`. Nothing of it exists yet.

- **What both share** is everything below the catalogue: the operations library, the projects folder, undo,
  jobs and the state folder. Two servers on one project already work, because everything that matters is
  locked and kept in files, not in memory; two sessions at once are tested today.
- **What each has** is its own list. `OperationCatalog` gets one method for each family. Opening a project,
  files, builds, tests and undo belong to both, so that either is enough by itself.
- **A running game** belongs to the server that started it. To play the same one from both, the play worker
  would have to be reachable by a name in the state folder. Better first to see whether anyone needs it.
- **How a client finds it:** one line in the first server's instructions and one check in `doctor`, both
  saying that 3D games have a server of their own and how it starts. No more than that.

## Next: spots where nothing happens

A script that played the finished Moth Light scored well by staying at the top of the screen, where
little could reach it. An agent that plays its own game tends to miss that. Play results could
report cheaply how long the player has been in one place without being touched, as a hint that a
spot is safe.

## Saves

A game that an agent plays or tests does not see what its player has saved. `play_start` and `tests_run`
give it a home folder of its own, one for each project, below the state folder and empty at the start, so
that the same steps end the same way. The answer says where it is and which files are in it. With
`"saves":"keep"` a play goes on from what the last one left, to try out loading. Before anything of the
game is loaded, `play_start` checks that every usual folder really lies there. Tests get the same folders
through the settings of the test run, and the build before them keeps the person's own home, because it
needs the packages there. A test that starts programs such as `git` finds no settings in its empty home.

Windows gives a program its folders without asking the environment. So the first `play_start` or
`tests_run` of a project is refused there, and the agent is told to ask the person. It goes ahead with
`"saves":"real"`, which is remembered for that project until a call asks for `fresh` or `keep`.

This holds for the usual folders of a person. A game can still write to a full path it names itself, or to
a folder of the computer, such as `/Applications` on a Mac, which no environment moves.

## Slow code

When at least a quarter of the ticks of a play took longer than the engine's budget for game logic,
the answer has `slowScripts`: how long they took, and up to three causes with the scene method, its
share of the time and, where the counts prove it, what to do. It comes from the engine's
[script reports](19-script-reports.md), which are always on here. Nothing is said when nothing was
slow, and a game on an engine from before those reports plays as usual, without it.

## Publishing, as designed

Not built. The order matters more than the tools: everything up to the last step can be repeated.

1. `release_check` finds what a store would reject, and `release_build` makes the packages. These
   two exist.
2. `store_prepare` fills a `store/` folder in the project: listing text, screenshots taken with
   `play_step` at each required size, the privacy answers. All of it is text and images in git.
3. `store_upload` sends a package and the listing to a *testing* track: App Store Connect
   (TestFlight), Google Play (internal testing), or itch.io or a static host for the web build. It
   cannot make anything public. Credentials are named, never passed: an App Store Connect key id
   whose key is in the login keychain, a Google service account file named by a variable.
4. `store_release` promotes a build that is already uploaded. It is a tool of its own, marked
   destructive and open-world and not idempotent, so a client can treat it differently from
   everything else. An optional `dryRun` returns exactly what would become public, where and for
   whom.

A person still has to open the developer accounts, accept their agreements and create the first
app record; no store offers those through an API.

## Open points for Josh

1. Everything an agent does through the server stays inside the projects folder, plus read-only
   import folders. Assumed, from the brief.
2. Signing keys and store credentials are referred to by name and never returned, logged or
   stored. Assumed, from the brief.
3. `GameEngine.Core` and the other packages are not on nuget.org, so `dotnet new install
   GameEngine.Templates` in the README does not work yet. New projects carry their own copies
   instead. The names are also free for anyone to take; publishing the packages, or at least
   reserving the names, settles both.
4. Settled: new games play sound on every platform.
5. A desktop build's window is titled "GameEngine.Runner.Avalonia" and has Avalonia's icon, which
   come from the shared runner and cannot be set by a game.
