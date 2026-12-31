using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Editor
{
    // The name is not settled yet. Everything a person reads takes it from here, and the mark
    // beside it is IconKind.Mark.
    public static class Product
    {
        public const string Name = "GameEngine";

        public const string Tool = "unscripted";

        public static string ConnectClaude(string projectsFolder) => $"{Tool} setup claude --write --projects \"{projectsFolder}\"";

        public static string ConnectCodex(string projectsFolder) => $"codex mcp add {Tool} -- {Tool} mcp --projects \"{projectsFolder}\"";

        /// <summary>
        /// The entry that every other assistant keeps in its list of MCP servers. The paths are
        /// complete ones, because an assistant starts the program without a shell to fill them in.
        /// </summary>
        public static string ConnectOther(string projectsFolder)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var program = Path.Combine(home, ".dotnet", "tools", Tool + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
            var entry = new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    [Tool] = new JsonObject { ["command"] = program, ["args"] = new JsonArray("mcp", "--projects", projectsFolder) }
                }
            };
            return entry.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
    }
}
