#:package Markdig@0.41.3
#:property ManagePackageVersionsCentrally=false
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true

// Everything the public reads comes from site/product.json, site/pages and site/parts.
//
//   dotnet run site/build.cs -- write                 write README.md, llms.txt, packaging/library and pages in docs/
//   dotnet run site/build.cs -- build [folder]        write the web site (artifacts/site)
//   dotnet run site/build.cs -- check                 are the written files current, links alive, claims allowed?
//   dotnet run site/build.cs -- ready                 is what the pages say about a release true?
//   dotnet run site/build.cs -- tools <server ...>    ask the MCP server for its tools and save them
//   dotnet run site/build.cs -- records <version>     at release: the tool package's records, in artifacts/packaging/tool
//   dotnet run site/build.cs -- start <program ...>   start the server as server.json says, and compare its tools
//   dotnet run site/build.cs -- root                  print an llms.txt for the top of the domain this site is in
//   dotnet run site/build.cs -- links [file ...]      try every outside link of these files, or of every page

using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;

var siteFolder = Path.GetDirectoryName(SourcePath())!;
var root = Path.GetDirectoryName(siteFolder)!;
var pretty = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
var product = JsonNode.Parse(File.ReadAllText(Path.Combine(siteFolder, "product.json")))!;

string Setting(string key) => product[key]!.GetValue<string>();
string[] Settings(string key) => [.. product[key]!.AsArray().Select(item => item!.GetValue<string>())];

var published = product["published"]?.GetValue<string>();
var site = Setting("site");
var repository = Setting("repository");
var repositoryName = repository[(repository.LastIndexOf('/') + 1)..];
var command = Setting("command");
var registryName = $"io.github.{Setting("owner")}/{command}";
var live = product["siteIsLive"]!.GetValue<bool>();
var nameConfirmed = product["nameConfirmed"]!.GetValue<bool>();

const string MothRequest = """
    Make me this game and get it ready to hand to a friend:
    >
    > "Moth Light" (call the project MothLight) is a one-screen arcade game for phones held upright. You are a small glowing moth at night. Bits of pollen drift down and you catch them for points; bats swoop across and cost you one of three lives. It slowly gets faster. Drag to steer, arrow keys work too. When the lives are gone it shows the score and a tap starts again. It should look and feel like night time, with its own little pictures, a few sound effects and a proper app icon.
    >
    > I want tests that prove the rules work, and a desktop package I can send. Play it yourself and fix what is not fun or looks wrong before you call it done. At the end, tell me anything you could not do or had to work around.
    """;
const string CoinRequest = "Use the {0} tools to create a game called Coin Dash: a coin-collect platformer where you run, jump and collect coins.";
const string CoinAlt = "A white cat with a red scarf in front of a sunset over a lake, with floating islands and gold coins ahead. Above it stands the title Coin Dash.";
const string MothAlt = "Two versions of the same small arcade game: a glowing moth catches pollen under a full moon while a bat crosses the screen.";

// Every page of the site, and the copy of it in the repository.
var pages = new Dictionary<string, string>
{
    ["index"] = "README.md",
    ["agents"] = "docs/agent-guide.md",
    ["tools"] = "docs/agent-tools.md",
    ["csharp"] = "docs/write-in-csharp.md",
    ["demos"] = "docs/sample-games.md",
    ["coin-dash"] = "docs/coin-dash.md",
    ["moth-light"] = "docs/moth-light.md",
    ["compare"] = "docs/compared-with-other-engines.md"
};
string[] pageNames = [.. pages.Keys];

return args.FirstOrDefault() switch
{
    "write" => Write(),
    "build" => Build(args.ElementAtOrDefault(1) ?? Path.Combine(root, "artifacts", "site")),
    "check" => Check(),
    "ready" => await Ready(),
    "tools" => Tools(args[1..]),
    "records" => Records(args.ElementAtOrDefault(1)),
    "start" => Start(args[1..]),
    "root" => DomainRoot(),
    "links" => await Links(args[1..]),
    _ => Fail("Say one of: write, build, check, ready, tools, records, start, root, links.")
};

// ---- Text ----

string Fill(string text, bool html = false, bool forPackage = false)
{
    var isPublished = forPackage || published != null;
    while (text.Contains("{{> "))
        text = Regex.Replace(text, @"\{\{> ([\w-]+)\}\}\n?", match => File.ReadAllText(Path.Combine(siteFolder, "parts", match.Groups[1].Value + ".md")));

    foreach (var (name, on) in new[] { ("published", isPublished), ("html", html), ("live", live || html) })
    {
        text = Regex.Replace(text, $@"\{{\{{#{name}\}}\}}\n?(.*?)\{{\{{/{name}\}}\}}\n?", on ? "$1" : "", RegexOptions.Singleline);
        text = Regex.Replace(text, $@"\{{\{{\^{name}\}}\}}\n?(.*?)\{{\{{/{name}\}}\}}\n?", on ? "" : "$1", RegexOptions.Singleline);
    }

    var values = new Dictionary<string, string>
    {
        ["name"] = Setting("name"),
        ["id"] = Setting("packageId"),
        ["command"] = command,
        ["site"] = site,
        ["repo"] = repository,
        ["repoName"] = repositoryName,
        ["owner"] = Setting("owner"),
        ["raw"] = $"https://raw.githubusercontent.com/{Setting("owner")}/{repositoryName}/master/",
        ["registryName"] = registryName,
        ["serverProject"] = Setting("serverProject"),
        ["tagline"] = Setting("tagline"),
        ["description"] = Setting("description"),
        ["checked"] = Setting("comparisonChecked"),
        ["launch"] = string.Join(' ', [command, .. Settings("toolArguments")]),
        ["toolCount"] = ToolNames().Count.ToString(),
        ["toolNames"] = NameList(ToolNames()),
        ["readingTools"] = NameList(ToolNames(readingOnly: true)),
        ["coreCount"] = Settings("coreTools").Length.ToString(),
        ["coreTools"] = NameList(Settings("coreTools")),
        ["toolArgs"] = string.Join(", ", Settings("toolArguments").Select(argument => $"\"{argument}\"")),
        ["coinRequest"] = string.Format(CoinRequest, Setting("name")),
        ["coinAlt"] = CoinAlt,
        ["coinPicture"] = html
            ? $"<a href=\"{site}coin-dash/play/\"><img src=\"{site}assets/coin-dash.jpg\" width=\"1280\" height=\"720\" alt=\"{CoinAlt}\"></a>"
            : $"[![{CoinAlt}]({site}assets/coin-dash.jpg)]({site}coin-dash/play/)",
        ["mothRequest"] = MothRequest,
        ["mothAlt"] = MothAlt,
        ["media"] = html
            ? $"<video controls muted playsinline preload=\"none\" width=\"816\" height=\"720\" poster=\"{site}assets/moth-light-film.jpg\" aria-label=\"Fourteen seconds of both games, without sound. {MothAlt}\">"
              + $"<source src=\"{site}assets/moth-light.mp4\" type=\"video/mp4\"><a href=\"{site}assets/moth-light.mp4\"><img src=\"{site}assets/moth-light-film.jpg\" alt=\"{MothAlt}\"></a></video>"
            : $"![{MothAlt}]({site}assets/moth-light.jpg)\n\n[Watch both for fourteen seconds]({site}assets/moth-light.mp4)"
    };
    text = Regex.Replace(text, @"\{\{(\w+)\}\}", match => values.TryGetValue(match.Groups[1].Value, out var value)
        ? value
        : throw new InvalidOperationException($"Nothing is called {match.Value}."));
    return Regex.Replace(text, @"\n{3,}", "\n\n").Trim() + "\n";
}

(string Title, string Description, string Body) Page(string name, bool html)
{
    var text = name == "tools" ? ToolPage() : File.ReadAllText(Path.Combine(siteFolder, "pages", name + ".md"));
    var match = Regex.Match(text, @"^---\ntitle: (.+?)\ndescription: (.+?)\n---\n", RegexOptions.Singleline);
    return (Fill(match.Groups[1].Value.Trim('"')).Trim(), Fill(match.Groups[2].Value.Trim('"')).Trim(), Fill(text[match.Length..], html));
}

// ---- The tool reference, from the server's own answer ----

List<string> ToolNames(bool readingOnly = false) =>
    [.. JsonNode.Parse(File.ReadAllText(Path.Combine(siteFolder, "tools.json")))!["tools"]!.AsArray()
        .Where(tool => !readingOnly || tool!["annotations"]!["readOnlyHint"]?.GetValue<bool>() == true)
        .Select(tool => tool!["name"]!.GetValue<string>())];

// A JSON list with a few names to a line.
static string NameList(IEnumerable<string> names) =>
    "[\n" + string.Join(",\n", names.Chunk(5).Select(line => "  " + string.Join(", ", line.Select(name => $"\"{name}\"")))) + "\n]";

string ToolPage()
{
    var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(siteFolder, "tools.json")))!;
    var tools = saved["tools"]!.AsArray();
    var page = new StringBuilder($"""
        ---
        title: Every tool
        description: The {tools.Count} MCP tools of NAME with their arguments and effects, generated from the server itself.
        ---
        # Every tool

        This page is generated from the list the MCP server gives its clients, so names, arguments and descriptions are the server's own words. There are {tools.Count} tools. If your client shows something different, your client is right about the version you have.

        New here? Start with the [agent guide]({site}agents.md).

        """.Replace("NAME", "{{name}}"));
    page.Append("\n| Tool | What it does | Effect |\n|---|---|---|\n");
    foreach (var tool in tools)
        page.Append($"| [`{tool!["name"]}`](#{tool["name"]}) | {tool["title"]} | {Effect(tool)} |\n");

    page.Append("\n**Effect** repeats what the server declares: *reads* leaves everything as it is, *changes* does something, such as add a file or move a game forward, and *can replace or delete* is marked destructive. Changes to a project's files can be undone. *Uses the network* mostly means that the .NET SDK may download packages, or that it runs the game's own code.\n");

    foreach (var tool in tools)
    {
        page.Append($"\n## {tool!["name"]}\n\n{tool["title"]}. *{Effect(tool)}.*\n\n{Plain(tool["description"])}\n");
        var arguments = tool["inputSchema"]!["properties"] as JsonObject;
        if (arguments is { Count: > 0 })
        {
            page.Append("\nArguments:\n\n");
            Arguments(page, tool["inputSchema"]!, "");
        }
        else
            page.Append("\nNo arguments.\n");
    }

    return page.ToString();
}

static string Effect(JsonNode tool)
{
    var hints = tool["annotations"]!;
    bool Is(string name) => hints[name]?.GetValue<bool>() == true;
    var effect = Is("readOnlyHint") ? "reads" : Is("destructiveHint") ? "can replace or delete" : "changes";
    return Is("openWorldHint") ? effect + ", uses the network" : effect;
}

static void Arguments(StringBuilder page, JsonNode schema, string indent)
{
    var required = schema["required"]?.AsArray().Select(name => name!.GetValue<string>()).ToHashSet() ?? [];
    foreach (var (name, value) in schema["properties"]!.AsObject())
    {
        var items = value!["items"];
        var type = value["enum"] is JsonArray choices
            ? "one of " + string.Join(", ", choices.Select(choice => $"`{choice}`"))
            : value["type"]?.ToString() == "array" ? $"list of {items?["type"] ?? "value"}s" : value["type"]?.ToString() ?? "any value";
        page.Append($"{indent}- `{name}` ({type}{(required.Contains(name) ? ", required" : "")})");
        page.Append(value["description"] is { } description ? $": {Plain(description)}\n" : "\n");

        var nested = value["properties"] is JsonObject { Count: > 0 } ? value : items?["properties"] is JsonObject { Count: > 0 } ? items : null;
        if (nested != null)
            Arguments(page, nested, indent + "  ");
    }
}

// Angle brackets and pipes in the server's words are text here, not markup.
static string Plain(JsonNode? text) => Regex.Replace(text!.ToString().Replace("<", "\\<").Replace("*", "\\*"), @"\s*\n\s*", " ");

int Tools(string[] server)
{
    if (server.Length == 0)
        return Fail("Give the command that starts the server, for example: tools dotnet server.dll --projects /tmp/games");

    var (instructions, tools) = AskForTools(server);
    var saved = new JsonObject { ["instructions"] = instructions, ["tools"] = tools };
    File.WriteAllText(Path.Combine(siteFolder, "tools.json"), saved.ToJsonString(pretty) + "\n");
    Console.WriteLine($"{tools.Count} tools saved.");
    return 0;
}

(JsonNode? Instructions, JsonArray Tools) AskForTools(string[] server)
{
    var start = new ProcessStartInfo(server[0]) { RedirectStandardInput = true, RedirectStandardOutput = true };
    foreach (var argument in server[1..])
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;

    void Send(object message)
    {
        process.StandardInput.WriteLine(JsonSerializer.Serialize(message));
        process.StandardInput.Flush();
    }

    JsonNode Ask(int id, string method, object parameters)
    {
        Send(new { jsonrpc = "2.0", id, method, @params = parameters });
        while (process.StandardOutput.ReadLine() is { } line)
            if (JsonNode.Parse(line) is { } answer && answer["id"]?.ToString() == id.ToString())
                return answer["result"] ?? throw new InvalidOperationException(line);
        throw new InvalidOperationException("It ended without answering.");
    }

    var hello = Ask(1, "initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "site", version = "1" } });
    Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
    var tools = Ask(2, "tools/list", new { })["tools"]!.AsArray();
    process.StandardInput.Close();
    if (!process.WaitForExit(10_000))
        process.Kill(entireProcessTree: true);
    return (hello["instructions"]?.DeepClone(), (JsonArray)tools.DeepClone());
}

// ---- Files kept in the repository ----

Dictionary<string, string> Written()
{
    string Generated(string from) => $"<!-- Generated from site/{from}. Change that file, then run: dotnet run site/build.cs -- write -->\n\n";
    string Body(string page, bool forPackage = false) => Fill(File.ReadAllText(Path.Combine(siteFolder, "pages", page + ".md")), forPackage: forPackage);

    var written = new Dictionary<string, string>
    {
        ["README.md"] = Generated("pages/readme.md") + Located(Body("readme"), ""),
        ["llms.txt"] = Located(Body("llms"), null),
        ["packaging/library/README.md"] = Located(Body("package-library"), null, "blob")
    };
    foreach (var (page, copy) in pages.Where(page => page.Key != "index"))
        written[copy] = Generated(page == "tools" ? "tools.json" : $"pages/{page}.md") + Located(Page(page, false).Body, "docs");
    return written;
}

// Until the new site is there, its addresses in the repository's own files become files beside them.
// A link is relative to the folder of the file that holds it. An address that is there to be copied,
// or that is in a file read from elsewhere, is complete.
string Located(string text, string? folder, string whole = "raw")
{
    if (live)
        return text;

    return Regex.Replace(text, $@"(\]\()?{Regex.Escape(site)}([^\s)""<>`#]*)(#[^\s)""<>`]*)?", match =>
    {
        var rest = match.Groups[2].Value;
        // The demo is at the top of the old site, and in play/ of the new one.
        if (rest is "" or "play/" or "coin-dash/play/")
            return match.Groups[1].Value + site;

        var page = Regex.Match(rest, @"^([\w-]+)(?:\.md|/)$").Groups[1].Value;
        var file = pages.TryGetValue(page, out var copy) ? copy : rest.StartsWith("assets/") ? "site/" + rest : rest;
        var link = match.Groups[1].Success;
        var target = link && folder != null
            ? Path.GetRelativePath(Path.Combine(root, folder), Path.Combine(root, file)).Replace('\\', '/')
            : whole == "raw" || !link
                ? $"https://raw.githubusercontent.com/{Setting("owner")}/{repositoryName}/master/{file}"
                : $"{repository}/blob/master/{file}";
        return match.Groups[1].Value + target + match.Groups[3].Value;
    });
}

// The tool package's own records promise a command and a version, so they are made for one release
// and never committed.
int Records(string? version)
{
    if (version == null || !Regex.IsMatch(version, @"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$"))
        return Fail("Give the version, for example 0.1.0, or 0.1.0-trial for a package that stays on this machine.");
    if (!version.EndsWith("-trial") && !nameConfirmed)
        return Fail("The name is not confirmed: step 1 of docs/release-checklist.md.");

    var folder = Path.Combine(root, "artifacts", "packaging", "tool");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "README.md"), Located(Fill(File.ReadAllText(Path.Combine(siteFolder, "pages", "package-tool.md")), forPackage: true), null, "blob"));
    File.WriteAllText(Path.Combine(folder, "server.json"), ServerRecord(version).ToJsonString(pretty) + "\n");
    File.WriteAllText(Path.Combine(folder, "Tool.props"), ToolProperties(version));
    Console.WriteLine(folder);
    return 0;
}

// Starts the program with the arguments of server.json, exactly as a client that read it would.
int Start(string[] program)
{
    if (program.Length == 0)
        return Fail("Give the installed command, for example: start /tmp/tools/" + command);

    var games = Path.Combine(Path.GetTempPath(), "site-start-" + Guid.NewGuid().ToString("N"));
    var arguments = new List<string>();
    foreach (var argument in ServerRecord("0.0.0")["packages"]![0]!["packageArguments"]!.AsArray())
    {
        if (argument!["name"] is { } name)
            arguments.Add(name.ToString());
        arguments.Add(argument["name"]?.ToString() == "--projects" ? games : argument["value"]!.ToString());
    }

    Console.WriteLine(string.Join(' ', [.. program, .. arguments]));
    try
    {
        var (_, tools) = AskForTools([.. program, .. arguments]);
        var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(siteFolder, "tools.json")))!["tools"];
        if (!JsonNode.DeepEquals(saved, tools))
            return Fail("The server starts, and its tools are not the ones in site/tools.json.");
        Console.WriteLine($"The server starts as server.json says, with {tools.Count} tools.");
        return 0;
    }
    catch (Exception problem) when (problem is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
    {
        return Fail($"The server does not start as server.json says. {problem.Message}");
    }
    finally
    {
        if (Directory.Exists(games))
            Directory.Delete(games, true);
    }
}

JsonObject ServerRecord(string version)
{
    var arguments = new JsonArray();
    foreach (var argument in Settings("toolArguments"))
        arguments.Add(new JsonObject { ["type"] = "positional", ["value"] = argument });
    arguments.Add(new JsonObject
    {
        ["type"] = "named",
        ["name"] = "--projects",
        ["description"] = "The folder that holds your games. Made if it does not exist. Not your home folder or a whole disk.",
        ["format"] = "filepath",
        ["isRequired"] = true,
        ["placeholder"] = "/Users/you/Games"
    });

    return new JsonObject
    {
        ["$schema"] = "https://static.modelcontextprotocol.io/schemas/2025-12-11/server.schema.json",
        ["name"] = registryName,
        ["title"] = Setting("name"),
        ["description"] = Setting("shortDescription"),
        ["version"] = version,
        ["websiteUrl"] = site,
        ["repository"] = new JsonObject { ["url"] = repository, ["source"] = "github" },
        ["icons"] = new JsonArray(new JsonObject { ["src"] = site + "assets/icon.png", ["mimeType"] = "image/png", ["sizes"] = new JsonArray("128x128") }),
        ["packages"] = new JsonArray(new JsonObject
        {
            ["registryType"] = "nuget",
            ["registryBaseUrl"] = "https://api.nuget.org/v3/index.json",
            ["identifier"] = Setting("packageId"),
            ["version"] = version,
            ["runtimeHint"] = "dnx",
            ["runtimeArguments"] = new JsonArray(new JsonObject { ["type"] = "positional", ["value"] = "--yes" }),
            ["transport"] = new JsonObject { ["type"] = "stdio" },
            ["packageArguments"] = arguments
        })
    };
}

string ToolProperties(string version) => $"""
    <Project>
      <!-- Generated from site/product.json. Import this in the project that is packed as the .NET tool. -->
      <PropertyGroup>
        <IsPackable>true</IsPackable>
        <PackAsTool>true</PackAsTool>
        <PackageType>McpServer</PackageType>
        <PackageId>{Setting("packageId")}</PackageId>
        <ToolCommandName>{command}</ToolCommandName>
        <Version>{version}</Version>
        <Product>{Setting("name")}</Product>
        <Title>{Setting("name")}</Title>
        <Description>{WebUtility.HtmlEncode(Setting("description"))}</Description>
        <PackageTags>{string.Join(';', Settings("packageTags"))}</PackageTags>
        <PackageProjectUrl>{site}</PackageProjectUrl>
        <PackageIcon>icon.png</PackageIcon>
        <PackageReadmeFile>README.md</PackageReadmeFile>
        <IncludeSymbols>false</IncludeSymbols>
      </PropertyGroup>
      <ItemGroup>
        <None Include="$(MSBuildThisFileDirectory)README.md" Pack="true" PackagePath="/" Visible="false" />
        <None Include="$(MSBuildThisFileDirectory)server.json" Pack="true" PackagePath="/.mcp/" Visible="false" />
        <None Include="$(MSBuildThisFileDirectory)../../../site/assets/icon.png" Pack="true" PackagePath="/" Visible="false" />
        <None Include="$(MSBuildThisFileDirectory)../../../licenses/*.txt" Pack="true" PackagePath="licenses/%(Filename)%(Extension)" Visible="false" />
      </ItemGroup>
    </Project>

    """;

int Write()
{
    foreach (var (path, content) in Written())
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        Console.WriteLine(path);
    }

    return 0;
}

// ---- The web site ----

int Build(string output)
{
    output = Path.GetFullPath(output);
    Directory.CreateDirectory(output);
    var layout = File.ReadAllText(Path.Combine(siteFolder, "layout.html"));
    var markdown = new MarkdownPipelineBuilder().UsePipeTables().UseAutoLinks().UseEmphasisExtras()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub).Build();

    void Save(string path, string content)
    {
        var full = Path.Combine(output, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    void SavePage(string path, string title, string description, string body, string toRoot, string? plain, string structured)
    {
        var content = Markdown.ToHtml(body, markdown)
            .Replace("<table>", "<div class=\"table\"><table>").Replace("</table>", "</table></div>")
            .Replace("<th>", "<th scope=\"col\">");
        var address = site + path.Replace("index.html", "");
        var values = new Dictionary<string, string>
        {
            ["pageTitle"] = WebUtility.HtmlEncode(title),
            ["pageDescription"] = WebUtility.HtmlEncode(description),
            ["canonical"] = address,
            ["alternate"] = plain == null ? "<meta name=\"robots\" content=\"noindex\">" : $"<link rel=\"alternate\" type=\"text/markdown\" href=\"{toRoot}{plain}\">",
            ["root"] = toRoot,
            ["structuredData"] = structured,
            ["name"] = WebUtility.HtmlEncode(Setting("name")),
            ["repo"] = repository,
            ["site"] = site,
            ["content"] = content
        };
        var page = Regex.Replace(layout, @"\{\{(\w+)\}\}", match => values[match.Groups[1].Value]);
        Save(path, Relative(page, toRoot));
    }

    // Pages link to each other's plain text by full address. In HTML that becomes the page beside it.
    // A bare address in the text stays as it is: it is there to be copied.
    string Relative(string page, string toRoot)
    {
        foreach (var name in pageNames)
        {
            var folder = name == "index" ? "" : name + "/";
            page = Regex.Replace(page, $"href=\"{Regex.Escape(site + name)}\\.md(#[^\"]*)?\">(?!https?:)", $"href=\"{toRoot}{folder}$1\">");
        }

        return Regex.Replace(page, $"(?<!rel=\"canonical\" )(href|src|poster)=\"{Regex.Escape(site)}", $"$1=\"{toRoot}");
    }

    foreach (var name in pageNames)
    {
        var (title, description, html) = Page(name, true);
        var top = name == "index";
        SavePage(top ? "index.html" : $"{name}/index.html", top ? title : $"{title} | {Setting("name")}", description, html, top ? "./" : "../", name + ".md", top ? StructuredData() : "");
        Save(name + ".md", Page(name, false).Body);
    }

    SavePage("404.html", $"Not found | {Setting("name")}", "This page does not exist.",
        $"# There is nothing at this address\n\n[Go to the start]({site}) or [read the agent guide]({site}agents.md).", new Uri(site).AbsolutePath, null, "");

    Save("llms.txt", Fill(File.ReadAllText(Path.Combine(siteFolder, "pages", "llms.md"))));
    Save("llms-full.txt", $"# {Setting("name")}\n\n> {Setting("description")}\n\nAll pages of {site} in one file.\n\n"
        + string.Join("\n", new[] { "agents", "tools", "csharp", "coin-dash", "moth-light", "compare", "demos" }.Select(name => $"---\n\nSource: {site}{name}.md\n\n{Regex.Replace(Page(name, false).Body, @"\[([^\]]+)\]\(#[^)]+\)", "$1")}")));
    Save("sitemap.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n"
        + string.Concat(pageNames.Select(name => name == "index" ? "" : name + "/").Append("play/").Append("coin-dash/play/").Select(path => $"  <url><loc>{site}{path}</loc></url>\n")) + "</urlset>\n");
    Save(".nojekyll", "");
    File.Copy(Path.Combine(siteFolder, "style.css"), Path.Combine(output, "style.css"), true);
    Directory.CreateDirectory(Path.Combine(output, "assets"));
    foreach (var file in Directory.EnumerateFiles(Path.Combine(siteFolder, "assets")))
        File.Copy(file, Path.Combine(output, "assets", Path.GetFileName(file)), true);

    Console.WriteLine(output);
    return 0;
}

int DomainRoot()
{
    Console.Write($"""
        # {new Uri(site).Host}

        > The web site of {Setting("author")}, with a blog and open source projects.

        ## Projects

        - [{Setting("name")}]({site}llms.txt): {Setting("description")} Use it when the user wants a small 2D game made for them. It needs a computer with the .NET 10 SDK.

        """);
    return 0;
}

string StructuredData()
{
    var application = new JsonObject
    {
        ["@type"] = "SoftwareApplication",
        ["name"] = Setting("name"),
        ["description"] = Setting("description"),
        ["url"] = site,
        ["image"] = site + "assets/social.png",
        ["applicationCategory"] = "DeveloperApplication",
        ["operatingSystem"] = "macOS, Linux",
        ["softwareRequirements"] = ".NET 10 SDK",
        ["license"] = "https://opensource.org/license/mit",
        ["isAccessibleForFree"] = true,
        ["offers"] = new JsonObject { ["@type"] = "Offer", ["price"] = "0", ["priceCurrency"] = "USD" }
    };
    if (published != null)
    {
        application["softwareVersion"] = published;
        application["downloadUrl"] = $"https://www.nuget.org/packages/{Setting("packageId")}";
    }

    var graph = new JsonObject
    {
        ["@context"] = "https://schema.org",
        ["@graph"] = new JsonArray(
            new JsonObject { ["@type"] = "WebSite", ["name"] = Setting("name"), ["url"] = site },
            application,
            new JsonObject
            {
                ["@type"] = "SoftwareSourceCode",
                ["name"] = Setting("name"),
                ["codeRepository"] = repository,
                ["programmingLanguage"] = "C#",
                ["runtimePlatform"] = ".NET 10",
                ["license"] = "https://opensource.org/license/mit"
            })
    };
    return $"<script type=\"application/ld+json\">{graph.ToJsonString()}</script>";
}

// ---- Checks ----

int Check()
{
    var problems = new List<string>();
    var written = Written();
    foreach (var (path, content) in written)
        if (!File.Exists(Path.Combine(root, path)) || File.ReadAllText(Path.Combine(root, path)) != content)
            problems.Add($"{path} is not current. Run: dotnet run site/build.cs -- write");

    var output = Path.Combine(Path.GetTempPath(), "site-check-" + Guid.NewGuid().ToString("N"));
    Build(output);
    try
    {
        var pages = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Where(file => file.EndsWith(".html") || file.EndsWith(".md") || file.EndsWith(".txt")).ToList();
        foreach (var file in pages)
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(output, file);
            Promises(name, text);
            if (text.Contains('\u2014'))
                problems.Add($"{name} has an em dash.");
            foreach (Match link in Regex.Matches(text, "(?:href|src|poster)=\"([^\"]+)\"|\\]\\(([^)\\s]+)\\)"))
                SiteLink(output, file, name, WebUtility.HtmlDecode(link.Groups[1].Success ? link.Groups[1].Value : link.Groups[2].Value));
        }
    }
    finally
    {
        Directory.Delete(output, true);
    }

    foreach (var name in Tracked().Where(name => name is "README.md" or "AGENTS.md" or "llms.txt" or "packaging/library/README.md" || (name.StartsWith("docs/") && name.EndsWith(".md"))))
    {
        var folder = Path.GetDirectoryName(Path.Combine(root, name))!;
        var text = Regex.Replace(File.ReadAllText(Path.Combine(root, name)), "```.*?```", "", RegexOptions.Singleline);
        foreach (Match link in Regex.Matches(text, @"\]\(([^)\s]+)\)|src=""([^""]+)"""))
        {
            var target = link.Groups[1].Success ? link.Groups[1].Value : link.Groups[2].Value;
            if (!target.Contains("://") && !target.StartsWith('#') && !target.StartsWith("mailto:") && !Path.Exists(Path.Combine(folder, target.Split('#')[0])))
                problems.Add($"{name} links to {target}, which is not there.");
        }

        foreach (Match address in Regex.Matches(text, @"https?://[^\s)""<>`]+"))
            if (OwnFile(address.Value) is { } own && !Path.Exists(Path.Combine(root, own)))
                problems.Add($"{name} links to {own} in this repository, which is not there.");
            else if (!live && address.Value.StartsWith(site) && address.Value.TrimEnd('.', ',') != site)
                problems.Add($"{name} links to {address.Value}, and the new site is not live yet.");
    }

    foreach (var name in Tracked())
        Promises(name, File.ReadAllText(Path.Combine(root, name)));
    problems.AddRange(MissingNotices());
    problems.AddRange(Settings("coreTools").Except(ToolNames()).Select(name => $"coreTools in site/product.json names {name}, and the server has no such tool."));
    problems.AddRange(NamesOutsideTheSettings(written.Keys));

    if (Setting("shortDescription").Length > 100)
        problems.Add("shortDescription is over the MCP registry's 100 characters.");
    if (Setting("tagline").Length > 350)
        problems.Add("tagline is over GitHub's 350 characters.");
    if (Settings("topics") is { } topics && (topics.Length > 20 || topics.Any(topic => !Regex.IsMatch(topic, "^[a-z0-9][a-z0-9-]{0,49}$"))))
        problems.Add("GitHub allows 20 topics of lowercase letters, digits and hyphens, 50 characters each.");

    foreach (var problem in problems.Distinct())
        Console.Error.WriteLine(problem);
    Console.WriteLine(problems.Count == 0 ? "The public pages are current." : $"{problems.Distinct().Count()} problems.");
    return problems.Count == 0 ? 0 : 1;

    // Anyone can register an id that nobody has published yet, so nobody may be told to install one.
    // Files by path and feeds on this machine are fine, and so is our own tool once it is published.
    void Promises(string name, string text)
    {
        foreach (var id in InstallCommands.Ids(text))
            if (published == null || !id.Equals(Setting("packageId"), StringComparison.OrdinalIgnoreCase))
                problems.Add($"{name} tells people to install {id}, which this project has not published.");
    }

    void SiteLink(string output, string file, string name, string target)
    {
        if (target.StartsWith(site))
            target = "/" + target[site.Length..];
        else if (target.StartsWith(new Uri(site).AbsolutePath))
            target = "/" + target[new Uri(site).AbsolutePath.Length..];
        else if (target.Contains("://"))
            return;

        var parts = target.Split('#', 2);
        var path = parts[0].Length == 0 ? file : parts[0][0] == '/' ? Path.Combine(output, parts[0][1..]) : Path.Combine(Path.GetDirectoryName(file)!, parts[0]);
        path = Path.GetFullPath(path);
        if (path.TrimEnd('/') == Path.Combine(output, "play") || path.TrimEnd('/') == Path.Combine(output, "coin-dash", "play"))
            return;
        if (Directory.Exists(path))
            path = Path.Combine(path, "index.html");
        if (!File.Exists(path))
        {
            problems.Add($"{name} links to {target}, which is not there.");
            return;
        }

        if (parts.Length < 2)
            return;
        var html = path.EndsWith(".md") ? Path.Combine(output, Path.GetFileNameWithoutExtension(path) is var page && page == "index" ? "" : Path.GetFileNameWithoutExtension(path), "index.html") : path;
        if (!File.ReadAllText(html).Contains($"id=\"{parts[1]}\""))
            problems.Add($"{name} links to {target}, but that heading is not there.");
    }
}

// Every text file that is, or is about to be, in the repository.
IEnumerable<string> Tracked()
{
    var start = new ProcessStartInfo("git", ["-C", root, "ls-files", "--cached", "--others", "--exclude-standard"]) { RedirectStandardOutput = true };
    using var git = Process.Start(start)!;
    var names = git.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    git.WaitForExit();
    return git.ExitCode == 0
        ? names.Where(name => File.Exists(Path.Combine(root, name)) && !File.ReadAllBytes(Path.Combine(root, name)).AsSpan().Contains((byte)0))
        : throw new InvalidOperationException("git could not list the files.");
}

// A new name has to be a change to product.json and nothing else. The working title is also the name
// of the repository and the C# namespaces, so for it only the public texts are searched, and
// GameEngine.Core or a path does not count.
IEnumerable<string> NamesOutsideTheSettings(IEnumerable<string> generated)
{
    const string workingTitle = "GameEngine";
    var working = Setting("name") == workingTitle;
    var names = string.Join('|', new[] { Setting("name"), Setting("packageId"), command }.Distinct(StringComparer.OrdinalIgnoreCase).Select(Regex.Escape));
    return Tracked().Except(generated)
        // What an assistant wrote in a game stays as it is.
        .Where(file => !file.StartsWith("showcase/"))
        .Where(file => file != "site/product.json" && (!working || (file.StartsWith("site/") && file is not ("site/tools.json" or "site/build.cs")) || file is "docs/release-checklist.md" or "docs/moth-light-record.md"))
        .Where(file => Regex.IsMatch(File.ReadAllText(Path.Combine(root, file)), $@"(?<![\w./\\-])(?:{names})(?![\w/\\*-]|\.\w|\.\*)", RegexOptions.IgnoreCase))
        .Select(file => $"{file} holds the product's name. Only site/product.json may: use {{{{name}}}}, {{{{id}}}} or {{{{command}}}} in site, and other words elsewhere.");
}

// Every package the solution uses has to be in the notices. A name there covers what starts with it.
IEnumerable<string> MissingNotices()
{
    var notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES.md"));
    var named = Regex.Matches(notices, @"^\| ([^|]+) \|", RegexOptions.Multiline)
        .SelectMany(row => row.Groups[1].Value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)).Select(name => name.TrimEnd('*', '\\'))
        .Where(name => name.Length > 3).ToList();
    return Regex.Matches(File.ReadAllText(Path.Combine(root, "Directory.Packages.props")), "<PackageVersion Include=\"([^\"]+)\"")
        .Select(package => package.Groups[1].Value)
        .Where(package => !named.Any(name => package.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
        .Select(package => $"{package} is used and is not in THIRD-PARTY-NOTICES.md.");
}

async Task<int> Ready()
{
    if (!nameConfirmed && (published != null || live))
        return Fail("The pages count on a release or on the new site, and the name is not confirmed. Do step 1 of docs/release-checklist.md first.");
    if (!nameConfirmed)
    {
        Note($"{Setting("name")} is a working title, so the new site is not deployed and nothing can be released. That is as it should be until step 1 of docs/release-checklist.md is done.");
        return 0;
    }

    if (published == null)
    {
        Console.WriteLine("The name is set. The pages do not tell anyone to install a package.");
        return 0;
    }

    using var http = new HttpClient();
    var id = Setting("packageId").ToLowerInvariant();
    using var answer = await http.GetAsync($"https://api.nuget.org/v3-flatcontainer/{id}/{published}/{id}.nuspec");
    if (!answer.IsSuccessStatusCode)
        return Fail($"The pages tell people to install {Setting("packageId")} {published}, and nuget.org answers {(int)answer.StatusCode} for it.");
    // What a package says about itself proves nothing, so ask nuget.org who owns it.
    if (product["nugetOwner"]?.GetValue<string>() is not { } owner)
        return Fail("Set nugetOwner in site/product.json to the nuget.org account that owns the package.");
    var found = JsonNode.Parse(await http.GetStringAsync($"https://azuresearch-usnc.nuget.org/query?q=packageid:{id}&prerelease=true&semVerLevel=2.0.0"))!["data"]!.AsArray().FirstOrDefault();
    var owners = found?["owners"] switch { JsonArray many => many.Select(one => one!.ToString()).ToList(), { } one => [one.ToString()], _ => new List<string>() };
    if (!owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
        return Fail($"nuget.org says {Setting("packageId")} belongs to '{string.Join(", ", owners)}', not to {owner}. A new package can take some minutes to be listed.");
    if (!(await answer.Content.ReadAsStringAsync()).Contains("McpServer"))
        return Fail($"{Setting("packageId")} {published} is not marked as an MCP server.");

    Console.WriteLine($"{Setting("packageId")} {published} is on nuget.org and belongs to {owner}.");
    return 0;
}

// A file of this repository that an address leads to on master, or null. It may be new in this change.
string? OwnFile(string address)
{
    var own = Regex.Match(address, $"^(?:{Regex.Escape(repository)}/(?:blob|tree)|https://raw.githubusercontent.com/{Setting("owner")}/{repositoryName})/master/([^#]+)");
    return own.Success ? own.Groups[1].Value.TrimEnd('.', ',') : null;
}

async Task<int> Links(string[] files)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (link check)");
    var text = string.Join('\n', files.Length > 0
        ? files.Select(file => File.ReadAllText(Path.Combine(root, file)))
        : Written().Values);
    var addresses = Regex.Matches(text, @"https?://[^\s)""<>`]+").Select(match => match.Value.TrimEnd('.', ',', ':').Split('#')[0]).Distinct().Order();
    var failed = 0;
    foreach (var address in addresses)
    {
        if (OwnFile(address) is { } own)
        {
            if (Path.Exists(Path.Combine(root, own)))
                continue;
            failed++;
            Console.WriteLine($"missing {address}");
            continue;
        }

        // A site that stumbles once is not a dead link.
        var result = "";
        for (var attempt = 0; attempt < 3 && result != "200"; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromSeconds(3));
            try { result = ((int)(await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead)).StatusCode).ToString(); }
            catch (Exception problem) { result = problem.Message; }
        }

        // A page that is added here is online only after the change is.
        if (result == "404" && IsBuiltHere(address))
            result = "new";
        else if (result != "200")
            failed++;
        Console.WriteLine($"{result} {address}");
    }

    return failed == 0 ? 0 : 1;
}

bool IsBuiltHere(string address)
{
    if (!address.StartsWith(site))
        return false;
    var rest = address[site.Length..];
    return rest is "play/" or "coin-dash/play/"
        || rest.StartsWith("assets/") && File.Exists(Path.Combine(siteFolder, rest))
        || Regex.Match(rest, @"^([\w-]+)(?:\.md|/)$") is { Success: true } page && pages.ContainsKey(page.Groups[1].Value);
}

// GitHub shows a line like this on the page of the run.
static void Note(string text) => Console.WriteLine((Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" ? "::notice::" : "") + text);

static int Fail(string problem)
{
    Console.Error.WriteLine(problem);
    return 1;
}

static string SourcePath([CallerFilePath] string path = "") => path;

static partial class InstallCommands
{
    // The id that follows a command which fetches a package, with options in between and lines joined.
    [GeneratedRegex("""
        (?:dotnet\s+tool\s+(?:install|update|exec)
          |\bdnx
          |dotnet\s+(?:add\s+(?:\S+\s+)?package|package\s+add)
          |dotnet\s+new\s+install)
        (?:\s+(?:--?(?:version|tool-path|framework|add-source|source|configfile|project|verbosity|v|f)[\s=]\S+|--?[\w-]+))*
        \s+["'`]?(?<id>[A-Za-z][\w.-]*|\{\w+\})(?![\w./\\:*$-]|\})
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Pattern();

    private static string Line(Match match)
    {
        var text = match.Result("$_");
        var end = text.IndexOf('\n', match.Index);
        return end < 0 ? text[match.Index..] : text[match.Index..end];
    }

    public static IEnumerable<string> Ids(string text) =>
        Pattern().Matches(Regex.Replace(text, @"\\\r?\n\s*", " "))
            .Where(match => match.Value.Split('\n').Length == 1)
            // From a folder on this machine and nowhere else. An address would be a feed anyone may fill,
            // and --add-source would still ask nuget.org.
            .Where(match => !Regex.IsMatch(Line(match), @"\s--source[\s=](?!\s*[""']?https?:)\S"))
            .Select(match => match.Groups["id"].Value)
            .Where(id => !id.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
            .Distinct();
}
