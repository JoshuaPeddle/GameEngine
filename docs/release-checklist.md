# Release checklist

What only the owner can do to make the tool public, in order. Everything else is prepared. Formats and rules were checked against the official pages on 2026-12-29; each step links to its source.

**How the install promise is kept honest.** The install command appears in the README, the site and `llms.txt` only when `published` in [`site/product.json`](../site/product.json) holds a version. The check `Ready for the public` then asks nuget.org for exactly that version, and that it was built from this repository. The site is not deployed when that fails. The package's own readme does show the install command, because nobody can see it before the package exists.

## 1. Search for trademarks, before anything is published

The name is **Playhatch**, with package id and command `playhatch`. `nameConfirmed` in `site/product.json` stays `false` until this step is done. Until then the check fails on purpose and the site is not deployed.

- **Needs:** a trademark search for software and games in the countries that matter to you, by you or a professional. Start with [Canada](https://ised-isde.canada.ca/cipo/trademark-search/srch), the [USA](https://tmsearch.uspto.gov/), the [EU](https://euipo.europa.eu/eSearch/) and [WIPO](https://branddb.wipo.int/). Search for "Playhatch" and for "Hatch". Nothing in this repository is a legal check.
- **What to look at first.** playhatch.com was the web site of Hatch, a game streaming service owned by Rovio. The service [closed at the end of 2020](https://www.gamedeveloper.com/game-platforms/rovio-quietly-shutters-game-streaming-service-hatch), and Rovio [announced in 2022](https://rovio.com/articles/rovio-ramps-down-hatch-game-streaming-tech) that it was winding the company down. The domain is still registered and showed no page on 2026-12-29. A trademark can outlive a service.
- **Free on 2026-12-29:** `playhatch` on nuget.org, npm, PyPI and crates.io, in the MCP registry, and as a GitHub account name.
- **Then** set `nameConfirmed` to `true`.
- **If the search says no:** change `name`, `packageId` and `command` in `site/product.json`, replace the wordmark files and `logo.svg` in `site/assets`, render `social.png` again (the command is in `site/social.html`), and run `dotnet run site/build.cs -- write`. After publishing, a new name means a new package.

## 2. Get the web address

Suggested: **playhatch.dev**, which suits a developer tool. It was not registered on 2026-12-29. The site also works where it is, at https://joshuapeddle.com/GameEngine/, at no cost.

- **Needs:** a domain registrar account and a yearly fee, then [a custom domain in the Pages settings](https://docs.github.com/en/pages/configuring-a-custom-domain-for-your-github-pages-site), then `site` in `site/product.json`.
- **Do it before publishing the package.** The address is inside the package and in the MCP registry, and old versions keep the old one.

## 3. Decide about the repository name

GitHub [redirects](https://docs.github.com/en/repositories/creating-and-managing-repositories/renaming-a-repository) web links, clones and issues from the old name. It does **not** redirect GitHub Pages: `/GameEngine/` would stop working and become `/playhatch/`, unless you have a custom domain. Never create a new repository with the old name, because that ends the redirects.

**Recommendation: rename the repository now, before the first release. Keep the C# names.**

| What | Change it? | Where |
|---|---|---|
| Repository | Yes, before the first release | Settings, General. Then `repository` and `site` in `site/product.json`. |
| Links in the code | Yes, with the repository | `Directory.Build.props`, `GameEngine.Analyzers/Rules.cs`, `GameEngine.Core/Utils/LevelSchema.cs`, the `$id` in both schema files and their copies in `templates/game`, `README.md` and `AGENTS.md` in `templates/game` |
| Folders and clones on your machines | Your choice | `git remote set-url origin <new address>` |
| Trusted publishing policy (step 4) | Create it after the rename | nuget.org |
| `GameEngine.*` namespaces, projects and assemblies | **No** | About 330 C# files, every open pull request, every existing game and every example an agent has seen. Users of the tool gain nothing. |
| `GameEngine.*` library package ids | Not now, but **before they are ever published** | The tool gives each game its own copies, so the libraries do not have to be on nuget.org. If you want them there, use `Playhatch.Core` and so on: the id `GameEngine` belongs to someone else, and a prefix that generic is unlikely to be reserved. Only `PackageId`, the template and the feed mapping for new games change; the namespaces stay. |

**Careful:** [`nuget.yml`](../.github/workflows/nuget.yml) pushes all five `GameEngine.*` library packages for any tag that starts with `v`, once a nuget.org key is set. Remove them from that workflow, or rename their ids, before you give it access.

## 4. nuget.org

1. **Merge the agent tools** and the packaging as a .NET tool. The tool's project imports [`packaging/tool/Tool.props`](../packaging/tool/Tool.props), which sets the id, command, description, tags, icon, readme, `.mcp/server.json` and the `McpServer` package type that nuget.org uses for [its list of MCP servers](https://www.nuget.org/packages?packagetype=mcpserver).
2. **Create an account** at [nuget.org](https://www.nuget.org/users/account/LogOn). Needs a Microsoft account with two-factor sign-in, and a public user name.
3. **Set up [trusted publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)**, so that no key is stored anywhere. Needs: repository owner `JoshuaPeddle`, the repository's name, and the workflow file `nuget.yml`. The workflow then needs `id-token: write` and the `NuGet/login@v1` step in place of `NUGET_API_KEY`.
4. **Try the package before it is public.** Pack it, install it from the folder with `dotnet tool install --global playhatch --add-source <folder>`, and follow the [agent guide](agent-guide.md) on a computer that has never seen this repository. Check that the command, its `mcp` argument and `--projects` are what the guide says. If not, change `toolArguments` in `site/product.json`. Try Windows too, or keep the note that says nobody has.
5. **Publish** `nextVersion`. A version on nuget.org can be hidden, never replaced or deleted.
6. **Reserve the prefix** `playhatch`: [write to account@nuget.org](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation) with your nuget.org display name and the prefixes `playhatch` and `Playhatch.*`. Reservation is not certain. Their criteria ask that the prefix clearly identifies you.

> Hello, I am the owner of the nuget.org account (display name). Please reserve the ID prefixes `playhatch` and `Playhatch.*` for it. They are the name of my open source game engine, at (repository address). The first package is https://www.nuget.org/packages/playhatch. Thank you.

## 5. Turn the install command on

When https://www.nuget.org/packages/playhatch shows the version:

1. Set `published` in `site/product.json` to it, for example `"0.1.0"`, and `nextVersion` to the next one.
2. Run `dotnet run site/build.cs -- write` and open a pull request. The check asks nuget.org.
3. Merge it. The site updates by itself.

## 6. The MCP registry

The [registry](https://modelcontextprotocol.io/registry/quickstart) is in preview, and several clients and directories read it. Do this after step 4, because it checks that the package's readme contains `mcp-name: io.github.JoshuaPeddle/playhatch`. It does.

```bash
brew install mcp-publisher
cd packaging/tool
mcp-publisher login github
mcp-publisher publish
```

**Needs:** a browser sign-in as JoshuaPeddle, which proves the name `io.github.JoshuaPeddle/...`. The version in `server.json` has to be the one on nuget.org, so use the file from the commit that was published.

## 7. Repository settings

| Setting | Value |
|---|---|
| Description | Describe a 2D game. Your AI agent builds it, plays it and packages it. Free, MIT licensed game engine for .NET with an MCP server. |
| Website | https://joshuapeddle.com/GameEngine/, or the new address |
| Topics (19 of at most 20) | mcp, mcp-server, model-context-protocol, ai-agents, claude-code, codex, game-engine, gamedev, game-development, 2d-game-engine, 2d, csharp, dotnet, dotnet-tool, skiasharp, avalonia, ecs, webassembly, android |
| Social preview | `site/assets/social.png`, 1280 by 640, under 1 MB. Settings, General, Social preview. |
| Required checks for `master` | `Pages are current` and `Ready for the public`. Without this a pull request with a false claim can still be merged, although the site will not show it. |
| Private vulnerability reporting | On, under Advanced Security. The tools run code, so people need a private way to report a hole. |

The first two rows and the topics can also be set with [`gh repo edit`](https://cli.github.com/manual/gh_repo_edit).

**Search engines:** add the site to [Google Search Console](https://search.google.com/search-console) and [Bing Webmaster Tools](https://www.bing.com/webmasters), and submit `sitemap.xml`. Needs a Google and a Microsoft account. A `robots.txt` only counts at the top of a domain, so this site has none of its own.

## 8. Tell people

Wait until a stranger can install it. Post as yourself, say that you made it, and answer questions. One place at a time: the first will find problems. Read each place's rules on the day, because the Reddit rules could not be checked here.

**[MCP servers list](https://github.com/punkpeye/awesome-mcp-servers/blob/main/CONTRIBUTING.md)**, a pull request under Gaming. It needs a listing on [Glama](https://glama.ai/mcp/servers) first, and a link back to that listing in the README.

> - [JoshuaPeddle/GameEngine](https://github.com/JoshuaPeddle/GameEngine) #️⃣ 🏠 🍎 🐧 - 2D game engine that agents drive themselves: create a game, draw its art, play it without a window, run its tests and package it for desktop, browser and Android.

**[Awesome .NET](https://github.com/quozd/awesome-dotnet/blob/master/CONTRIBUTING.md)**, a pull request under Game. It asks for projects that are stable, so do this later.

> [Playhatch](https://github.com/JoshuaPeddle/GameEngine) - 2D game engine with scenes in C#, tests that run without a window, and an MCP server so that AI agents can build and play games.

**[Show HN](https://news.ycombinator.com/showhn.html)**. It has to be something people can run, and you have to be there to talk about it. Do not ask anyone to vote.

> **Show HN: Playhatch, a 2D game engine that AI agents can use by themselves**
>
> I made a small 2D game engine in C#, and then gave it an MCP server so that an agent can do everything through it: write scenes, draw pixel art, play the game with scripted input, look at screenshots, run tests and build a package. Nothing needs a window, so it works on a server.
>
> To test it I gave two different assistants the same paragraph about a moth that catches pollen. Both finished, in about 20 and 10 minutes. Both games are on the site, with what went wrong: one of them has a safe corner where nothing can reach you.
>
> It is 2D only, no iPhone build is proven, and nobody has run the Windows packages yet. MIT licensed, no account. I would like to know where your agent gets stuck.

**r/mcp**, and **r/ClaudeAI** with its showcase label if it still has one.

> **I made an MCP server that is a whole 2D game engine**
>
> About 30 tools: create a project, edit scenes and levels, draw pictures, make sounds, play step by step with screenshots, run tests, package. A game only advances when the agent says so, so the same input always gives the same result, and it can check its own work.
>
> What surprised me was how often the agents found their own mistakes once they could see the screen. What still fails: they cannot hear, and they settle into safe corners when they play. Free, MIT, made by me. Every tool is listed on the site.

**r/csharp**

> **A small 2D engine where scenes are plain C# and tests play the game**
>
> `Engine.Tick` advances one frame with no window, so a unit test can play a level. Levels are strict JSON, and an analyzer warns about common mistakes in game code. .NET 10, SkiaSharp, MIT. It also has an MCP server, but you do not need an agent to use it. I made it and would value criticism of the scene API.

**r/gamedev** and other game making groups: many people there dislike AI made games and tool announcements. Take part first, and do not post an announcement.

**[itch.io](https://itch.io/tools)**, as a free tool. Needs an itch.io account.

> Describe a 2D game to your AI agent and it makes one you can play: art, sounds, tests and a package. Free and open source. Works with Claude Code, Codex and other MCP clients. You need the .NET 10 SDK. 2D only.

## After each release

- Change `published` and `nextVersion`, and run `write`.
- Publish the new `server.json` to the MCP registry.
- Look at the limits in `site/parts/limits.md`. Take out what is no longer true, and add what you learned.
