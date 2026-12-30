using System.Reflection;

namespace GameEngine.Editor.Graph.Worker;

// Plays one scene for the logic graph, in a process of its own. Started and spoken to the way
// GameEngine.Editor.PlayWorker is (pull request 109), so that one worker can serve both.
internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: GameEngine.Editor.Graph.Worker <game assembly> <package folders>");
            return 2;
        }

        string game = Path.GetFullPath(args[0]);
        // Games look for their content "beside the binary" through AppContext.BaseDirectory.
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.GetDirectoryName(game) + Path.DirectorySeparatorChar);

        var context = new GameLoadContext(game, args[1].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        var worker = context.LoadFromAssemblyPath(typeof(Program).Assembly.Location);
        return (int)worker.GetType("GameEngine.Editor.Graph.Worker.PlayLoop", throwOnError: true)!
            .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [game])!;
    }
}
