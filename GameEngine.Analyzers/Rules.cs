using Microsoft.CodeAnalysis;

namespace GameEngine.Analyzers;

internal static class Rules
{
    public const string SuggestionKey = "Suggestion";
    public const string KeysMappedKey = "KeysMapped";
    private const string Category = "GameEngine";
    private const string HelpFile = "https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/docs/20-analyzer.md";

    // These can still be wrong about unusual code. The compiler is given them as suggestions, and
    // GameEngine.Core.targets shows them as warnings that TreatWarningsAsErrors does not fail on.
    public static readonly string[] Soft = ["GAME002", "GAME004", "GAME006", "GAME007"];

    public static readonly DiagnosticDescriptor UnknownAsset = Rule("GAME001", "The manifest has no such asset",
        "No {0} is named '{1}' in {2}, so this throws when it runs.{3}", atEndOfCompilation: true);

    public static readonly DiagnosticDescriptor MisspelledTag = Rule("GAME002", "No entity has this tag",
        "Nothing in this project creates an entity tagged '{0}', so this never finds one. Did you mean '{1}'?",
        atEndOfCompilation: true);

    public static readonly DiagnosticDescriptor RunsTwice = Rule("GAME003", "A oneShot callback also runs on release",
        "This runs twice for each press: once when the action starts and again when it ends. "
        + "Use input.OnPressed(action, handler) to run it once.");

    public static readonly DiagnosticDescriptor UseOnPressed = Rule("GAME004", "OnPressed runs something once per press",
        "This callback exists only to ignore the release. input.OnPressed(action, handler) runs once per press "
        + "and needs no entity. Map the action's keys before calling it.", atEndOfCompilation: true);

    public static readonly DiagnosticDescriptor CannotRevive = Rule("GAME005", "A destroyed entity cannot be brought back",
        "Setting Active to true does not bring an entity back: once Active is false the entity is removed for good at the "
        + "end of the frame. Create a new entity, or hide this one with ShouldDraw instead of destroying it. "
        + "Only taking back a removal from earlier in the same frame works: if that is what this does, put "
        + "'#pragma warning disable GAME005' above it.");

    public static readonly DiagnosticDescriptor LoadsEveryFrame = Rule("GAME006", "Loading in every frame",
        "{0} loads the same thing again in every frame, because {1} calls it unconditionally. Do it in Initialize and keep the result in a field.");

    public static readonly DiagnosticDescriptor WalksEveryEntity = Rule("GAME007", "Walking every entity to find a few",
        "{0} walks every entity in every frame to pick some out. {1} returns just those, from a cache.");

    private static DiagnosticDescriptor Rule(string id, string title, string message, bool atEndOfCompilation = false) =>
        new(id, title, message, Category, Soft.Contains(id) ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning, isEnabledByDefault: true,
            helpLinkUri: $"{HelpFile}#{id.ToLowerInvariant()}",
            customTags: atEndOfCompilation ? [WellKnownDiagnosticTags.CompilationEnd] : []);
}
