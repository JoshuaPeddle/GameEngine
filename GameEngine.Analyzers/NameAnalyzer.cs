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
            var project = new Project(types);
            start.RegisterOperationAction(operation => project.Call((IInvocationOperation)operation.Operation), OperationKind.Invocation);
            start.RegisterOperationAction(operation => project.Create((IObjectCreationOperation)operation.Operation), OperationKind.ObjectCreation);
            start.RegisterOperationAction(operation => project.Compare((IBinaryOperation)operation.Operation), OperationKind.Binary);
            start.RegisterOperationAction(operation => project.Assign((ISimpleAssignmentOperation)operation.Operation), OperationKind.SimpleAssignment);
            start.RegisterSyntaxNodeAction(node => project.Literal((LiteralExpressionSyntax)node.Node), SyntaxKind.StringLiteralExpression);
            start.RegisterSyntaxNodeAction(node => project.Interpolation((InterpolatedStringExpressionSyntax)node.Node),
                SyntaxKind.InterpolatedStringExpression);
            start.RegisterCompilationEndAction(end => project.Report(end));
        });
    }

    private sealed class Project(EngineTypes types)
    {
        private readonly ConcurrentBag<(string Section, string Kind, string Name, Location Location)> assetLookups = [];
        private readonly ConcurrentBag<(string Tag, Location Location)> tagLookups = [];
        private readonly ConcurrentBag<(string Value, Location Location)> literals = [];
        private readonly ConcurrentBag<(string Prefix, string Suffix)> assembled = [];
        private readonly ConcurrentBag<string> created = [];
        private readonly ConcurrentBag<string?> manifests = [];
        private int levelLoads;

        public void Call(IInvocationOperation call)
        {
            var method = call.TargetMethod;
            var owner = method.ContainingType;
            if (EngineTypes.Is(owner, types.Assets) && AssetLookups.TryGetValue(method.Name, out var lookup))
            {
                if (EngineTypes.Argument(call, "name") is { } name && EngineTypes.ConstantString(name.Value) is { } asset)
                    assetLookups.Add((lookup.Section, lookup.Kind, asset, name.Value.Syntax.GetLocation()));
                return;
            }

            if ((EngineTypes.Is(owner, types.EntityManager) && TagLookups.Contains(method.Name))
                || (EngineTypes.Is(owner, types.CollisionEvent) && method.Name == "TryMatch"))
            {
                foreach (var argument in call.Arguments)
                    if (argument is { ArgumentKind: ArgumentKind.Explicit, Parameter: { } parameter }
                        && parameter.Name.EndsWith("tag", StringComparison.OrdinalIgnoreCase))
                        LookUpTag(argument.Value);
                return;
            }

            if (EngineTypes.Is(owner, types.Scene) && method.Name == "LoadAssets") LoadManifest(call.Arguments);
            if (EngineTypes.Is(owner, types.AssetManifest) && method.Name.StartsWith("Load", StringComparison.Ordinal)) LoadManifest(call.Arguments);
            if (EngineTypes.Is(owner, types.AssetManifest) && method.Name.StartsWith("Parse", StringComparison.Ordinal)) manifests.Add(null);
            if ((EngineTypes.Is(owner, types.LevelFile) && method.IsStatic && method.Name.StartsWith("Load", StringComparison.Ordinal))
                || (EngineTypes.Is(owner, types.LevelManager) && method.Name == "LoadLevelIntoScene"))
                Interlocked.Increment(ref levelLoads);
            CreateTags(call.Arguments);
        }

        public void Create(IObjectCreationOperation creation)
        {
            if (EngineTypes.Is(creation.Type, types.Assets)) LoadManifest(creation.Arguments);
            CreateTags(creation.Arguments);
        }

        public void Compare(IBinaryOperation comparison)
        {
            if (comparison.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)) return;
            if (types.IsTagOf(comparison.LeftOperand, out _)) LookUpTag(comparison.RightOperand);
            else if (types.IsTagOf(comparison.RightOperand, out _)) LookUpTag(comparison.LeftOperand);
        }

        public void Assign(ISimpleAssignmentOperation assignment)
        {
            if (types.IsTagOf(assignment.Target, out _) && EngineTypes.ConstantString(assignment.Value) is { } tag) created.Add(tag);
        }

        public void Literal(LiteralExpressionSyntax literal)
        {
            literals.Add((literal.Token.ValueText, literal.GetLocation()));
            if (literal.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum)
                assembled.Add(sum.Left == literal ? (literal.Token.ValueText, string.Empty) : (string.Empty, literal.Token.ValueText));
        }

        public void Interpolation(InterpolatedStringExpressionSyntax text)
        {
            string prefix = (text.Contents.FirstOrDefault() as InterpolatedStringTextSyntax)?.TextToken.ValueText ?? string.Empty;
            string suffix = (text.Contents.LastOrDefault() as InterpolatedStringTextSyntax)?.TextToken.ValueText ?? string.Empty;
            assembled.Add((prefix, suffix));
        }

        public void Report(CompilationAnalysisContext context)
        {
            var declared = DeclaredNames.Read(context.Options.AdditionalFiles, context.CancellationToken);
            if (declared.IsIncomplete) return;
            ReportAssets(context, declared);
            ReportTags(context, declared);
        }

        // Says nothing unless every manifest the code loads is one the compiler was shown.
        private void ReportAssets(CompilationAnalysisContext context, DeclaredNames declared)
        {
            if (!declared.HasManifest || manifests.Any(path => path == null || !declared.Covers(path))) return;
            foreach (var (section, kind, name, location) in assetLookups)
            {
                var known = declared.Assets(section);
                if (known.Contains(name)) continue;
                string? suggestion = Spelling.Closest(name, known);
                context.ReportDiagnostic(Diagnostic.Create(Rules.UnknownAsset, location, Suggest(suggestion),
                    kind, name, declared.ManifestNames, suggestion == null ? string.Empty : $" Did you mean '{suggestion}'?"));
            }
        }

        // A tag can come from anywhere, so one is reported only when no other text in the project
        // could be it and it is a near miss for a tag the project is seen to create.
        private void ReportTags(CompilationAnalysisContext context, DeclaredNames declared)
        {
            if (levelLoads > 0 && !declared.HasLevels) return;
            var lookupLocations = new HashSet<Location>(tagLookups.Select(lookup => lookup.Location));
            var mentioned = new HashSet<string>(literals.Where(literal => !lookupLocations.Contains(literal.Location))
                .Select(literal => literal.Value).Concat(created).Concat(declared.LevelTags), StringComparer.Ordinal);
            var makes = new HashSet<string>(created.Concat(declared.LevelTags), StringComparer.Ordinal);

            foreach (var (tag, location) in tagLookups)
            {
                if (mentioned.Contains(tag) || CouldBeAssembled(tag) || Spelling.Closest(tag, makes) is not { } suggestion) continue;
                context.ReportDiagnostic(Diagnostic.Create(Rules.MisspelledTag, location, Suggest(suggestion), tag, suggestion));
            }
        }

        private bool CouldBeAssembled(string tag) => assembled.Any(part =>
            part.Prefix.Length + part.Suffix.Length > 0
            && tag.StartsWith(part.Prefix, StringComparison.Ordinal) && tag.EndsWith(part.Suffix, StringComparison.Ordinal));

        private void LookUpTag(IOperation value)
        {
            if (EngineTypes.ConstantString(value) is { } tag) tagLookups.Add((tag, EngineTypes.Unwrap(value).Syntax.GetLocation()));
        }

        // Games wrap CreateEntity in helpers of their own, which nearly always call the parameter a tag.
        private void CreateTags(ImmutableArray<IArgumentOperation> arguments)
        {
            foreach (var argument in arguments)
                if (argument.Parameter is { Type.SpecialType: SpecialType.System_String } parameter
                    && parameter.Name.EndsWith("tag", StringComparison.OrdinalIgnoreCase)
                    && EngineTypes.ConstantString(argument.Value) is { } tag)
                    created.Add(tag);
        }

        private void LoadManifest(ImmutableArray<IArgumentOperation> arguments)
        {
            var path = arguments.FirstOrDefault(argument => argument.Parameter?.Type.SpecialType == SpecialType.System_String);
            manifests.Add(path == null ? null : EngineTypes.ConstantString(path.Value));
        }

        private static ImmutableDictionary<string, string?> Suggest(string? suggestion) => suggestion == null
            ? ImmutableDictionary<string, string?>.Empty
            : ImmutableDictionary<string, string?>.Empty.Add(Rules.SuggestionKey, suggestion);
    }
}
