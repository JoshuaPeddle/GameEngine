using System.Text.Json;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Mcp;

// The engine comes with this program. What it builds on, such as SkiaSharp and Avalonia, comes from
// nuget.org the first time a game needs it. Making a game once fetches all of it, and from then on
// games can be made, tested and packaged for this machine's desktop without a network.
internal static class PrepareCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> options)
    {
        var folder = Directory.CreateTempSubdirectory("game-editor-prepare-").FullName;
        try
        {
            string[] here = [.. options, "--projects", Path.Combine(folder, "games"), "--state", Path.Combine(folder, "state")];
            await using var session = new EditorSession(SessionArguments.Parse(here).Options);
            var operations = OperationCatalog.For(session).ToDictionary(operation => operation.Name);
            foreach (var (what, operation, arguments) in new[]
                     {
                         ("Making a game", "project_create", """{ "name": "Prepared" }"""),
                         ("Building and testing it", "tests_run", """{ "waitSeconds": 300 }"""),
                         ("Packaging it", "release_build", """{ "platform": "desktop", "waitSeconds": 300 }""")
                     })
            {
                Console.WriteLine($"{what}. The first time, this fetches packages.");
                var result = await operations[operation].InvokeAsync(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!, default);
                while (result.Data["status"]?.GetValue<string>() == "running")
                    result = await session.Jobs.WaitAsync(result.Data["job"]!.GetValue<string>(), null, 300, default);
                if (result.Failed)
                    throw new OperationException(result.ToJson());
            }

            Console.WriteLine("Done. New games no longer need a network on this machine.");
            return 0;
        }
        catch (OperationException problem)
        {
            Console.Error.WriteLine(problem.Message);
            return 1;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
