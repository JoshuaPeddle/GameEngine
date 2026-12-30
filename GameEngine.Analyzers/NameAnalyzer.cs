using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>GAME001 and GAME002: names looked up in code that nothing in the project declares.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NameAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableDictionary<string, (string Section, string Kind)> AssetLookups =
        new Dictionary<string, (string, string)>
        {
            ["GetTexture"] = ("textures", "texture"),
            ["GetAnimation"] = ("animations", "animation"),
            ["GetSound"] = ("sounds", "sound")
        }.ToImmutableDictionary();

    private static readonly ImmutableHashSet<string> TagLookups =
        ["GetEntityWithTag", "GetEntitiesWithTag", "RequireEntityWithTag"];

    // Parts of the engine that use entities without ever creating one.
    private static readonly ImmutableHashSet<string> EngineAssemblies =
        ["GameEngine.Core", "GameEngine.UI.Avalonia", "GameEngine.Runner.Avalonia", "GameEngine.Audio.Sdl"];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Rules.UnknownAsset, Rules.MisspelledTag];

    // Generated code is read, because a tag it creates is real, and never reported on.
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.RegisterCompilationStartAction(start =>
        {
            if (EngineTypes.Find(start.Compilation) is not { } types) return;
            var origins = new Origins(start.Compilation);
            origins.Register(start);
            var project = new Project(types, origins);
            start.RegisterOperationAction(operation => project.Call((IInvocationOperation)operation.Operation), OperationKind.Invocation);
            start.RegisterOperationAction(operation => project.Refer((IMethodReferenceOperation)operation.Operation), OperationKind.MethodReference);
            start.RegisterOperationAction(operation => project.Create((IObjectCreationOperation)operation.Operation), OperationKind.ObjectCreation);
            start.RegisterOperationAction(operation => project.Compare((IBinaryOperation)operation.Operation), OperationKind.Binary);
            start.RegisterOperationAction(operation => project.Assign(operation.Operation), OperationKind.SimpleAssignment,
                OperationKind.CompoundAssignment, OperationKind.CoalesceAssignment);
            start.RegisterSyntaxNodeAction(node => project.Mention((LiteralExpressionSyntax)node.Node), SyntaxKind.StringLiteralExpression);
            start.RegisterCompilationEndAction(end => project.Report(end));
        });
    }

    private sealed class Project(EngineTypes types, Origins origins)
    {
        private readonly ConcurrentBag<(IOperation Assets, string Section, string Kind, string Name, Location Location)> assetLookups = [];
        private readonly ConcurrentBag<(string Tag, Location Location)> tagLookups = [];
        private readonly ConcurrentBag<(string Value, Location Location)> literals = [];
        private readonly ConcurrentBag<IOperation?> tagsGiven = [];
        private readonly ConcurrentBag<IOperation?> levelsLoaded = [];

        public void Call(IInvocationOperation call)
        {
            var method = call.TargetMethod;
            var owner = method.ContainingType;
            if (EngineTypes.Is(owner, types.Assets) && AssetLookups.TryGetValue(method.Name, out var lookup))
            {
                if (EngineTypes.Argument(call, "name") is { } name && EngineTypes.ConstantString(name.Value) is { } asset && call.Instance != null)
                    assetLookups.Add((call.Instance, lookup.Section, lookup.Kind, asset, name.Value.Syntax.GetLocation()));
            }
            else if ((EngineTypes.Is(owner, types.EntityManager) && TagLookups.Contains(method.Name))
                || (EngineTypes.Is(owner, types.CollisionEvent) && method.Name == "TryMatch"))
            {
                foreach (var argument in call.Arguments)
                    if (argument is { ArgumentKind: ArgumentKind.Explicit, Parameter: { } parameter }
                        && parameter.Name.EndsWith("tag", StringComparison.OrdinalIgnoreCase))
                        LookUpTag(argument.Value);
            }
            else if (EngineTypes.Is(owner, types.EntityManager) && method.Name == "CreateEntity")
            {
                tagsGiven.Add(EngineTypes.Argument(call, "tag")?.Value);
            }
            else if (EngineTypes.Is(owner, types.LevelManager) && method.Name == "LoadLevelIntoScene")
            {
                levelsLoaded.Add(EngineTypes.Argument(call, "levelPath")?.Value);
            }
            else if (EngineTypes.Is(owner, types.LevelFile) && method.IsStatic && method.Name.StartsWith("Load", StringComparison.Ordinal))
            {
                levelsLoaded.Add(method.Name == "LoadFromFile" ? EngineTypes.Argument(call, "filePath")?.Value : null);
            }
        }

        public void Refer(IMethodReferenceOperation reference)
        {
            if (reference.Method.Name == "CreateEntity" && EngineTypes.Is(reference.Method.ContainingType, types.EntityManager)) tagsGiven.Add(null);
        }

        // A level or an entity put together in code can hold any tag.
        public void Create(IObjectCreationOperation creation)
        {
            if (creation.Type is { Name: "EntityData" or "LevelBuilder" or "LevelFile" } type
                && type.ContainingNamespace.ToDisplayString() == "GameEngine.Core.Utils")
                tagsGiven.Add(null);
        }

        public void Compare(IBinaryOperation comparison)
        {
            if (comparison.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)) return;
            if (types.IsTagOf(comparison.LeftOperand, out _)) LookUpTag(comparison.RightOperand);
            else if (types.IsTagOf(comparison.RightOperand, out _)) LookUpTag(comparison.LeftOperand);
        }

        public void Assign(IOperation operation)
        {
            if (operation is IAssignmentOperation assignment && types.IsTagOf(assignment.Target, out _))
                tagsGiven.Add(operation is ICompoundAssignmentOperation ? null : assignment.Value);
        }

        public void Mention(LiteralExpressionSyntax literal) => literals.Add((literal.Token.ValueText, literal.GetLocation()));

        public void Report(CompilationAnalysisContext context)
        {
            var declared = DeclaredNames.Read(context.Options.AdditionalFiles, context.CancellationToken);
            if (declared.IsIncomplete) return;
            ReportAssets(context, declared);
            ReportTags(context, declared);
        }

        // Says nothing about an Assets it cannot trace to a manifest the compiler was shown.
        private void ReportAssets(CompilationAnalysisContext context, DeclaredNames declared)
        {
            var sources = new ManifestSources(types, origins);
            foreach (var (assets, section, kind, name, location) in assetLookups)
            {
                if (sources.PathsOf(assets) is not { } paths || !paths.All(declared.Covers)) continue;
                var known = declared.Assets(section, paths);
                if (known.Contains(name)) continue;
                string? suggestion = Spelling.Closest(name, known);
                context.ReportDiagnostic(Diagnostic.Create(Rules.UnknownAsset, location, Suggest(suggestion),
                    kind, name, string.Join(", ", paths), suggestion == null ? string.Empty : $" Did you mean '{suggestion}'?"));
            }
        }

        // Says nothing unless every tag in the project can be traced to where it is written.
        private void ReportTags(CompilationAnalysisContext context, DeclaredNames declared)
        {
            if (tagLookups.IsEmpty || OthersMayCreateEntities(context.Compilation)) return;

            var sources = new TagSources(types, origins);
            foreach (var given in tagsGiven)
                if (given == null) sources.Open();
                else sources.Add(given);

            var levels = new TagSources(types, origins);
            foreach (var path in levelsLoaded)
                if (path == null) levels.Open();
                else levels.Add(path);
            if (sources.IsOpen || levels.IsOpen || !levels.Tags.All(declared.CoversLevel)) return;
            if (!levelsLoaded.IsEmpty && levels.Tags.Count == 0) return;
            foreach (string tag in declared.LevelTags) sources.Tags.Add(tag);

            var lookupLocations = new HashSet<Location>(tagLookups.Select(lookup => lookup.Location));
            var mentioned = new HashSet<string>(literals.Where(literal => !lookupLocations.Contains(literal.Location))
                .Select(literal => literal.Value), StringComparer.Ordinal);

            foreach (var (tag, location) in tagLookups)
            {
                if (mentioned.Contains(tag) || sources.CouldMake(tag) || Spelling.Closest(tag, sources.Tags) is not { } suggestion) continue;
                context.ReportDiagnostic(Diagnostic.Create(Rules.MisspelledTag, location, Suggest(suggestion), tag, suggestion));
            }
        }

        private static bool OthersMayCreateEntities(Compilation compilation) => compilation.SourceModule.ReferencedAssemblySymbols
            .Any(assembly => !EngineAssemblies.Contains(assembly.Name)
                && assembly.Modules.Any(module => module.ReferencedAssemblies.Any(reference => reference.Name == "GameEngine.Core")));

        private void LookUpTag(IOperation value)
        {
            if (EngineTypes.ConstantString(value) is { } tag) tagLookups.Add((tag, EngineTypes.Unwrap(value).Syntax.GetLocation()));
        }

        private static ImmutableDictionary<string, string?> Suggest(string? suggestion) => suggestion == null
            ? ImmutableDictionary<string, string?>.Empty
            : ImmutableDictionary<string, string?>.Empty.Add(Rules.SuggestionKey, suggestion);
    }
}
