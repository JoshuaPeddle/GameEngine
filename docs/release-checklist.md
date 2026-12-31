# Release checklist

What only the owner can do to make the tool public, in order. Everything else is prepared. Formats and rules were checked against the official pages on 2026-12-29; each step links to its source.

**The name.** The product has no final name. Everything uses a working title, and this page says "(name)" and "(id)" where the real ones will go. They live only in [`site/product.json`](../site/product.json), and CI fails when another file holds them.

**How the install promise is kept honest.** Anyone can register a package id that nobody has published yet. So no file in this repository may tell people to install a package that this project has not published. CI searches every file for such commands. The install command appears in the README, the site and `llms.txt` only when `published` in `site/product.json` holds a version. The check `Ready for the public` then asks nuget.org for that version, and whether it belongs to the account in `nugetOwner`. The new site is not deployed when that fails. While `nameConfirmed` is `false`, the check says so and passes, and joshuapeddle.com/GameEngine goes on showing only the demo. The package's own readme and its registry record are made at release and are never committed.

## 1. Choose the name, before anything is published

- **Needs:** a name, and a trademark search for software and games in the countries that matter to you, by you or a professional. Start with [Canada](https://ised-isde.canada.ca/cipo/trademark-search/srch), the [USA](https://tmsearch.uspto.gov/), the [EU](https://euipo.europa.eu/eSearch/) and [WIPO](https://branddb.wipo.int/). Nothing in this repository is a legal check.
- **Also look for earlier use:** search the web for the name with "game", open every web address that starts with it, and look at what was there before. A trademark can outlive a service.
- **Claim first, write later.** Register the web address and the accounts you want before the name appears in this repository, because it is public.
- **Then** set `name`, `packageId`, `command` and `nameConfirmed` in `site/product.json`, and run `dotnet run site/build.cs -- write`. Merging that deploys the new site. When you have seen it there, set `siteIsLive` to `true` and run `write` again: until then the README links to files in the repository. The working title's package id belongs to someone else on nuget.org, so nothing can be published under it.

## 2. Get the web address

The site works where it is, at https://joshuapeddle.com/UnscriptedEngine/, at no cost. An address of its own is optional.

- **Needs:** a domain registrar account and a yearly fee, then [a custom domain in the Pages settings](https://docs.github.com/en/pages/configuring-a-custom-domain-for-your-github-pages-site), then `site` in `site/product.json`.
- **Do it before publishing the package.** The address is inside the package and in the MCP registry, and old versions keep the old one.
- **A file for the top of the domain.** Agents look for `llms.txt` at the top of a domain, and this site is in a folder of joshuapeddle.com, which has none. `dotnet run site/build.cs -- root` prints a short one that points here. Put it beside `index.html` in the repository of your main site, so that it is served as https://joshuapeddle.com/llms.txt. With an address of its own, this site serves its `llms.txt` at the top by itself, and the extra file is optional.

## 3. Decide about the repository name

GitHub [redirects](https://docs.github.com/en/repositories/creating-and-managing-repositories/renaming-a-repository) web links, clones and issues from the old name. It does **not** redirect GitHub Pages: `/GameEngine/` would stop working and move to the new name, unless you have a custom domain. Never create a new repository with the old name, because that ends the redirects.

**Recommendation: rename the repository as soon as the new name is claimed, and before the first release. Keep the C# names.**

| What | Change it? | Where |
|---|---|---|
| Repository | Yes, before the first release | Settings, General. Then `repository` and `site` in `site/product.json`. |
| Links in the code | Yes, with the repository | `Directory.Build.props`, `GameEngine.Analyzers/Rules.cs`, `GameEngine.Core/Utils/LevelSchema.cs`, the `$id` in both schema files and their copies in `templates/game`, `README.md` and `AGENTS.md` in `templates/game` |
| Folders and clones on your machines | Your choice | `git remote set-url origin <new address>` |
| Trusted publishing policy (step 4) | Create it after the rename | nuget.org |
| `GameEngine.*` namespaces, projects and assemblies | **No** | About 330 C# files, every open pull request, every existing game and every example an agent has seen. Users of the tool gain nothing. |
| `GameEngine.*` library package ids | Not now, but **before they are ever published** | The tool gives each game its own copies, so the libraries do not have to be on nuget.org. If you want them there, use ids that start with the new name: a prefix as generic as the old one is unlikely to be reserved. Only `PackageId`, the template and the feed mapping for new games change; the namespaces stay. |

## 4. nuget.org

The workflow [`nuget.yml`](../.github/workflows/nuget.yml), called "Release the tool", packs the tool for six platforms, installs it from those packages alone, makes a game with it and starts it as its registry record says. It publishes only when you start it by hand on `master` and tick the box. No tag or push does it, and a version that ends in `-trial` is never published. The engine's libraries are not published on their own.

1. **Create an account** at [nuget.org](https://www.nuget.org/users/account/LogOn). Needs a Microsoft account with two-factor sign-in, and a public user name. Put that name in `nugetOwner` in `site/product.json`.
2. **Prepare the repository, before trusted publishing.** In Settings, Environments, make one called `nuget`. Required, or the workflow refuses to publish:
   - Under "Required reviewers", add yourself. When you start the workflow yourself, you also approve it yourself, so this is a second, deliberate step and not a second person. Add someone else as well if there is someone.
   - Under "Deployment branches and tags", choose "Selected branches and tags" and add one rule: the branch `master`.

   The workflow asks GitHub for these settings before it makes anything, and refuses when it gets no answer. Nobody has tried yet whether its token may read them. If it refuses although both are set, that is the first thing to look at.

   In Settings, Secrets and variables, Actions, add a variable `NUGET_USER` with your nuget.org user name.
3. **Set up [trusted publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)** there, so that no key is stored anywhere. Needs: repository owner `JoshuaPeddle`, the repository's name, workflow file `nuget.yml`, environment `nuget`.
4. **Try it first.** Start the workflow with the version and without the box. Download the packages it made, and follow the [agent guide](agent-guide.md) on a computer that has never seen this repository, installing from that folder with `--source`. Do not use `--add-source`, which would also ask nuget.org. Try Windows too, or keep the note that says nobody has.
5. **Publish:** start it again with the box ticked. A version on nuget.org can be hidden, never replaced or deleted.
6. **Ask for the prefix:** [write to account@nuget.org](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation) with your nuget.org display name and the prefixes you want. Reservation is not certain. Their criteria ask that the prefix clearly identifies you.

> Hello, I am the owner of the nuget.org account (display name). Please reserve the ID prefix (name) for it. It is the name of my open source game engine, at (repository address). The first package is (package address). Thank you.

## 5. Turn the install command on

When the package's page on nuget.org shows the version:

1. Set `published` in `site/product.json` to it, for example `"0.1.0"`.
2. Run `dotnet run site/build.cs -- write` and open a pull request. The check asks nuget.org.
3. Merge it. The site updates by itself.

## 6. The MCP registry

The [registry](https://modelcontextprotocol.io/registry/quickstart) is in preview, and several clients and directories read it. Do this after step 4, because it checks that the published package's readme holds the server's registry name. The records put it there.

Take the version's commit, make the records again, and publish `server.json` from their folder:

```bash
brew install mcp-publisher
dotnet run site/build.cs -- records <version>
cd artifacts/packaging/tool
mcp-publisher login github
mcp-publisher publish
```

**Needs:** a browser sign-in as JoshuaPeddle, which proves the name `io.github.JoshuaPeddle/...`.

## 7. Repository settings

| Setting | Value |
|---|---|
| Description | Describe a 2D game. Your AI agent builds it, plays it and packages it. Free, MIT licensed game engine for .NET with an MCP server. |
| Website | https://joshuapeddle.com/UnscriptedEngine/, or the new address |
| Topics (19 of at most 20) | mcp, mcp-server, model-context-protocol, ai-agents, claude-code, codex, game-engine, gamedev, game-development, 2d-game-engine, 2d, csharp, dotnet, dotnet-tool, skiasharp, avalonia, ecs, webassembly, android |
| Social preview | `site/assets/social.png`, 1280 by 640, under 1 MB. Settings, General, Social preview. |
| Required checks for `master` | `Pages are current` and `Ready for the public`. Without this a pull request with a false claim can still be merged, although the site will not show it. |
| Private vulnerability reporting | On, under Advanced Security. The tools run code, so people need a private way to report a hole. |

The first two rows and the topics can also be set with [`gh repo edit`](https://cli.github.com/manual/gh_repo_edit).

**Search engines:** add the site to [Google Search Console](https://search.google.com/search-console) and [Bing Webmaster Tools](https://www.bing.com/webmasters), and submit `sitemap.xml`. Needs a Google and a Microsoft account. A `robots.txt` only counts at the top of a domain, so this site has none of its own.

## 8. Tell people

Wait until a stranger can install it. Post as yourself, say that you made it, and answer questions. One place at a time: the first will find problems. Read each place's rules on the day, because the Reddit rules could not be checked here.

**[MCP servers list](https://github.com/punkpeye/awesome-mcp-servers/blob/main/CONTRIBUTING.md)**, a pull request under Gaming. It needs a listing on [Glama](https://glama.ai/mcp/servers) first, and a link back to that listing in the README.

> - [JoshuaPeddle/(name)](repository address) #️⃣ 🏠 🍎 🐧 - 2D game engine that agents drive themselves: create a game, draw its art, play it without a window, run its tests and package it for desktop, browser and Android.

**[Awesome .NET](https://github.com/quozd/awesome-dotnet/blob/master/CONTRIBUTING.md)**, a pull request under Game. It asks for projects that are stable, so do this later.

> [(name)](repository address) - 2D game engine with scenes in C#, tests that run without a window, and an MCP server so that AI agents can build and play games.

**[Show HN](https://news.ycombinator.com/showhn.html)**. It has to be something people can run, and you have to be there to talk about it. Do not ask anyone to vote.

> **Show HN: (name), a 2D game engine that AI agents can use by themselves**
>
> I made a small 2D game engine in C#, and then gave it an MCP server so that an agent can do everything through it: write scenes, draw pixel art, play the game with scripted input, look at screenshots, run tests and build a package. Nothing needs a window, so it works on a server.
>
> To test it I gave two different assistants the same request, for a game about a moth that catches pollen. Both finished, in 19 and 10 minutes. The site has a short film of both games, the request and what went wrong: one of them has a safe spot where little can reach you.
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

- Change `published`, and run `write`.
- Publish the new `server.json` to the MCP registry, as in step 6.
- Look at the limits in `site/parts/limits.md`. Take out what is no longer true, and add what you learned.
