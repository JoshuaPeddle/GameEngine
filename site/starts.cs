// Starts a browser game in a browser without a window, and fails when it does not come up:
//   dotnet run site/starts.cs -- <folder or address> [picture.png]
// A build can succeed and still not run, for example without its native graphics library.
// CHROME names the browser when it is not google-chrome or chromium.
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length is 0 or > 2) { Console.Error.WriteLine("usage: starts.cs <folder or address> [picture.png]"); return 2; }

string address = Directory.Exists(args[0]) ? Serve(Path.GetFullPath(args[0])) : args[0];
string profile = Directory.CreateTempSubdirectory("starts-").FullName;
using var browser = Process.Start(new ProcessStartInfo(FindBrowser(), ["--headless=new", "--no-sandbox", "--no-first-run", "--remote-debugging-port=0",
    "--user-data-dir=" + profile, "--enable-unsafe-swiftshader", "--window-size=1280,720", "about:blank"]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
browser.BeginErrorReadLine();
browser.BeginOutputReadLine();
try
{
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    string portFile = Path.Combine(profile, "DevToolsActivePort");
    while (!File.Exists(portFile) || File.ReadAllLines(portFile).Length < 2) await Task.Delay(100, limit.Token);
    using var http = new HttpClient();
    var pages = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{File.ReadAllLines(portFile)[0]}/json/list", limit.Token))!.AsArray();
    using var page = new ClientWebSocket();
    await page.ConnectAsync(new Uri((string)pages.First(p => (string?)p!["type"] == "page")!["webSocketDebuggerUrl"]!), limit.Token);

    var errors = new List<string>();
    int sent = 0;
    await Ask("Runtime.enable");
    await Ask("Page.enable");
    await Ask("Page.navigate", new() { ["url"] = address });

    var clock = Stopwatch.StartNew();
    string state = "";
    while (clock.Elapsed < TimeSpan.FromSeconds(60))
    {
        await Task.Delay(500, limit.Token);
        var answer = await Ask("Runtime.evaluate", new()
        {
            ["expression"] = "document.body?.innerText.includes('could not start') ? 'failed' : document.querySelector('#out canvas')?.width > 0 && !document.getElementById('loading') ? 'started' : 'loading'",
        });
        state = (string?)answer["result"]?["value"] ?? "";
        if (state is "started" or "failed") break;
    }

    await Task.Delay(2000, limit.Token);
    var shot = await Ask("Page.captureScreenshot");
    if (args.Length == 2) File.WriteAllBytes(args[1], Convert.FromBase64String((string)shot["data"]!));

    bool isGood = state == "started";
    Console.WriteLine($"{(isGood ? "It starts" : "It does not start")} ({state}, {clock.Elapsed.TotalSeconds:F0} s): {address}");
    // The loader retries a failed download and logs each try, so errors explain a failure and do not make one.
    if (!isGood)
        foreach (var error in errors.Select(e => e.Split('\n')[0]).Distinct().Take(8)) Console.WriteLine("  " + error);
    return isGood ? 0 : 1;

    async Task<JsonNode> Ask(string method, JsonObject? parameters = null)
    {
        int id = ++sent;
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? [] };
        await page.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, limit.Token);
        while (true)
        {
            using var text = new MemoryStream();
            var buffer = new byte[65536];
            WebSocketReceiveResult part;
            do { part = await page.ReceiveAsync(buffer, limit.Token); text.Write(buffer, 0, part.Count); } while (!part.EndOfMessage);
            var got = JsonNode.Parse(text.ToArray())!;
            if ((string?)got["method"] == "Runtime.exceptionThrown")
                errors.Add((string?)got["params"]!["exceptionDetails"]!["exception"]?["description"] ?? (string?)got["params"]!["exceptionDetails"]!["text"] ?? "an error");
            if ((string?)got["method"] == "Runtime.consoleAPICalled" && (string?)got["params"]!["type"] == "error")
                errors.Add(string.Join(" ", got["params"]!["args"]!.AsArray().Select(a => (string?)a!["description"] ?? a["value"]?.ToString())));
            if ((int?)got["id"] == id)
                return got["result"] ?? throw new InvalidOperationException($"{method}: {got["error"]}");
        }
    }
}
finally
{
    browser.Kill(entireProcessTree: true);
    browser.WaitForExit();
    try { Directory.Delete(profile, recursive: true); } catch (IOException) { }
}

static string FindBrowser()
{
    if (Environment.GetEnvironmentVariable("CHROME") is { Length: > 0 } named) return named;
    var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
    return new[] { "google-chrome", "chromium", "chromium-browser" }.SelectMany(name => folders.Select(folder => Path.Combine(folder, name)))
        .Append("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome").FirstOrDefault(File.Exists)
        ?? throw new InvalidOperationException("No Chrome or Chromium found. Set CHROME to its path.");
}

static string Serve(string folder)
{
    var listener = new HttpListener();
    int port = Random.Shared.Next(20000, 60000);
    listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    listener.Start();
    _ = Task.Run(async () =>
    {
        while (true)
        {
            var request = await listener.GetContextAsync();
            _ = Task.Run(() => Send(request, folder));
        }
    });
    return $"http://127.0.0.1:{port}/";
}

static void Send(HttpListenerContext request, string folder)
{
    try
    {
        string name = Uri.UnescapeDataString(request.Request.Url!.AbsolutePath).TrimStart('/');
        string file = Path.GetFullPath(Path.Combine(folder, name is "" ? "index.html" : name));
        if (!file.StartsWith(folder + Path.DirectorySeparatorChar) || !File.Exists(file)) { request.Response.StatusCode = 404; return; }
        request.Response.ContentType = Path.GetExtension(file) switch
        {
            ".html" => "text/html", ".js" or ".mjs" => "text/javascript", ".wasm" => "application/wasm", ".css" => "text/css", ".json" => "application/json", _ => "application/octet-stream",
        };
        using var content = File.OpenRead(file);
        request.Response.ContentLength64 = content.Length;
        content.CopyTo(request.Response.OutputStream);
    }
    catch (HttpListenerException) { }
    finally { request.Response.Close(); }
}
