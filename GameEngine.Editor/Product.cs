namespace GameEngine.Editor
{
    // The name is not settled yet. Everything a person reads takes it from here, and the mark
    // beside it is IconKind.Mark.
    public static class Product
    {
        public const string Name = "GameEngine";

        public const string Tool = "gameengine";

        public static string ConnectClaude(string projectsFolder) => $"{Tool} setup claude --write --projects \"{projectsFolder}\"";

        public static string ConnectOther(string projectsFolder) => $"{Tool} setup --projects \"{projectsFolder}\"";
    }
}
