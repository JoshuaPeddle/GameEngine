using System.Reflection;

namespace GameEngine.Editor.PlayWorker;

// Runs one game scene for the editor operations library, in its own process: scene code can
// loop forever, exhaust memory or call Environment.Exit, and none of that may take the
// session that asked for it down. Requests arrive on stdin and answers leave on stdout.
internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 1 && args[0] == Supervisor.Argument)
            return Supervisor.Run(args[1], args[2..]);

        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: GameEngine.Editor.PlayWorker <game assembly> <package folders>");
            return 2;
        }

        var gameAssembly = Path.GetFullPath(args[0]);
        var packageFolders = args[1].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        // Games resolve "beside the binary" through AppContext.BaseDirectory.
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.GetDirectoryName(gameAssembly) + Path.DirectorySeparatorChar);

        var context = new GameLoadContext(gameAssembly, packageFolders);
        var worker = context.LoadFromAssemblyPath(typeof(Program).Assembly.Location);
        var run = worker.GetType("GameEngine.Editor.PlayWorker.PlayLoop", throwOnError: true)!
            .GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;

        return (int)run.Invoke(null, [gameAssembly])!;
    }
}
