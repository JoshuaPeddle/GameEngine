# {{name}}

> {{description}}

{{^published}}
Status: the tool is not on nuget.org yet. The agent guide shows how to build it from source.
{{/published}}
{{#published}}
Install: `dotnet tool install --global {{id}}`, then connect your client: `{{launch}} --projects ~/Games` is a stdio MCP server.
{{/published}}

Important notes:

- 2D only. The tools cannot make 3D games. A separate MCP server for 3D is planned and not available.
- The server runs on the user's machine over stdio. It needs the .NET 10 SDK, and no account or API key.
- Whoever can call the tools can run C# code as the user. It is not a sandbox.
- Call `doctor` first, then `engine_reference` with `["overview"]` before writing a scene.
- The C# namespaces are `GameEngine.*`.

## Docs

- [Agent guide]({{site}}agents.md): setup for Claude Code, Codex and any stdio MCP client, a first game step by step, limits, common mistakes and recovery
- [Every tool]({{site}}tools.md): names, arguments and effects, generated from the server
- [Write a game in C#]({{site}}csharp.md): start by hand, without an agent

## Background

- [Moth Light]({{site}}moth-light.md): what two assistants made from one paragraph, with times and problems
- [Compared with other engines]({{site}}compare.md): when to choose Godot, Unity, GDevelop, MonoGame or Phaser instead
- [Source code]({{repo}}): MIT licensed

## Optional

- [All pages in one file]({{site}}llms-full.txt)
- [Sample games]({{site}}demos.md): written by hand in C#
- [Scripting guide](https://raw.githubusercontent.com/{{owner}}/{{repoName}}/master/docs/16-scripting.md): patterns, quiet failures and costs
- [Engine reference](https://raw.githubusercontent.com/{{owner}}/{{repoName}}/master/docs/engine-reference.md): components, input, assets, level files
