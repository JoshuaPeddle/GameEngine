# {{name}}

> {{description}}

{{^published}}
Status: new, with no package on nuget.org. Do not install a package with this name from anywhere: build from source as below.
{{/published}}

### Use this when

- The user wants a small 2D game and wants you to make it: code, pictures, simple sounds, tests and a package.
- There is no display. Games are played with scripted input and seen through screenshots.
- The result should be an ordinary C# project that the user keeps.

### Do not use this when

- The game is 3D. Nothing here helps with it. Separate tools for 3D are planned and not available.
- The user already has a project in another engine, or wants to build in a visual editor.
- The computer has no .NET 10 SDK and the user does not want it. A phone or a chat without tools on a computer cannot run this.
- The code must be contained. The tools compile and run C# as the user, and are not a sandbox.

### Install

Needs the .NET 10 SDK{{^published}} and git{{/published}}. No account and no API key.

{{> install}}

### Connect

It is a stdio MCP server. The command is `{{launch}} --projects <folder for games>`. The folder must not be the home folder or a whole disk.

{{> connect}}

Start a new session, then call `doctor`, then `engine_reference` with `["overview"]` before writing a scene. The C# namespaces are `GameEngine.*`.

### When something fails

- **The server does not start:** run the same command with `--help`. Use full paths, because clients do not expand `~`. In Codex set `startup_timeout_sec = 30`.
- **No tools in the session:** start a new session.
- **An answer has a job id and no result:** call `job_wait` with it. Do not start the job again.
- **A change was refused:** read the file again and repeat your change. The message names what is allowed.
- **The game stands still:** time passes only in `play_step`. 60 ticks are one second.
- **From a shell without MCP:** a game ends with its command, so give `play_start` all its steps.
- **A mistake some changes ago:** `history`, then `undo`.

## Docs

- [Agent guide]({{site}}agents.md): setup for Claude Code, Codex and any stdio MCP client, a first game step by step, limits, common mistakes and recovery
- [Every tool]({{site}}tools.md): names, arguments and effects, generated from the server
- [Write a game in C#]({{site}}csharp.md): start by hand, without an agent

## Background

- [Moth Light]({{site}}moth-light.md): what two assistants made from the same request, with times and problems
- [Compared with other engines]({{site}}compare.md): when to choose Godot, Unity, GDevelop, MonoGame or Phaser instead
- [Source code]({{repo}}): MIT licensed

## Optional

{{#live}}
- [All pages in one file]({{site}}llms-full.txt)
{{/live}}
- [Sample games]({{site}}demos.md): written by hand in C#
- [Scripting guide](https://raw.githubusercontent.com/{{owner}}/{{repoName}}/master/docs/16-scripting.md): patterns, quiet failures and costs
- [Engine reference](https://raw.githubusercontent.com/{{owner}}/{{repoName}}/master/docs/engine-reference.md): components, input, assets, level files
