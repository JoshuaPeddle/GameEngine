using GameEngine.Editor.Mcp;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;

// One program for everything: the server, the same operations as commands, and what helps to set
// them up. Options may stand before or after the command.
var (words, options) = Arguments.Split(args);

if (words is ["help", ..] || options.Contains("--help") || (args.Length == 0 && !Console.IsInputRedirected))
{
    Console.WriteLine($"""
        {Product.Name} {Product.Version}. Makes 2D games, by hand or with an AI agent.

        usage: {Product.Command} mcp --projects <folder> [options]
                                    Start the MCP server on stdin and stdout, for an agent's client.
               {Product.Command} setup [claude | codex | json | names] [--projects <folder>] [--write | --remove [file]]
                                    Print what a client needs to start it. With --write, set it up; with
                                    --remove, take it out again. For json, --key <name> says where the file
                                    keeps its servers and --timeout-key <name> adds a time limit under that
                                    name. An entry that is there keeps its other options; --replace writes it
                                    anew. names prints every tool, for a client that allows each by name.
               {Product.Command} doctor
                                    Say what this machine can build, and how to fix what is missing.
               {Product.Command} doctor --config <file>
                                    Start the server from a client's settings file, as that client will.
               {Product.Command} prepare
                                    Fetch what new games need, so that they can be made without a network.
               {Product.Command} <operation> [arguments as JSON, or - for stdin] --projects <folder> [options]
                                    Do one thing the server's tools do. Prints one JSON value.
               {Product.Command} operations [name]
                                    List the operations, or show one with its arguments.

        {SessionArguments.Usage}
          --images <folder>           For an operation: save its pictures here. Defaults to the temporary folder.
          --list-tools                Print the names of the server's tools, one per line, and stop.
          --version, --help

        Each operation is a session of its own, so name the project with --project. A running game does
        not outlive its command: give play_start its steps, and continue with "recording": "last".
        Exits with 0 when the work was done; with 1 when it was refused, with an "error", or did not
        succeed, as when a build, a test or the game itself failed; and with 130 or 143 when stopped.
        """);
    return 0;
}

if (options.Contains("--version"))
{
    Console.WriteLine(Product.Version);
    return 0;
}

if (options.Contains("--list-tools"))
{
    Console.WriteLine(OperationCatalog.Describe(operations => string.Join('\n', operations.Select(operation => operation.Name))));
    return 0;
}

return words switch
{
    [] or ["mcp"] => await ServerCommand.RunAsync(options),
    ["setup", ..] => SetupCommand.Run([.. words.Skip(1)], options),
    ["prepare"] => await PrepareCommand.RunAsync(options),
    ["doctor"] when options.Contains("--config") => await ClientCheck.RunAsync(options),
    ["doctor"] when !Console.IsOutputRedirected => await DoctorCommand.RunAsync(options),
    _ => await OperationCommand.RunAsync(words, options)
};
