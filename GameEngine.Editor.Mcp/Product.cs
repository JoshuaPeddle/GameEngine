using System.Reflection;

namespace GameEngine.Editor.Mcp;

// What this program is called. The build decides, in the project file or in the properties that
// a release generates, so that a new name changes nothing in the code.
internal static class Product
{
    private static readonly Assembly Program = typeof(Product).Assembly;

    public static string Name { get; } = Program.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "GameEngine";

    public static string Command { get; } =
        Program.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(fact => fact.Key == "Command")?.Value ?? "gameengine";

    /// <summary>Without what the build adds about the commit.</summary>
    public static string Version { get; } =
        (Program.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0").Split('+')[0];
}
