using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Runtime;

// Playing a scene here must not touch the player's own saves. File paths in the game's code are
// sent to a temporary folder as it is compiled; anything that cannot be redirected stops Play.
internal static class Sandbox
{
    private static readonly HashSet<string> FileTypes = ["File", "Directory", "FileStream", "StreamWriter", "StreamReader", "FileInfo", "DirectoryInfo", "DriveInfo", "FileSystemWatcher"];

    // Namespaces that reach outside the process by some other road.
    private static readonly string[] Outside = ["System.Net", "System.IO.IsolatedStorage", "System.IO.Pipes", "System.IO.MemoryMappedFiles", "System.IO.Compression", "System.Data", "Microsoft.Win32", "Microsoft.Data"];

    public static bool IsFileType(ITypeSymbol? type) => type != null && FileTypes.Contains(type.Name) && type.ContainingNamespace?.ToDisplayString() == "System.IO";

    public static bool TakesPath(IMethodSymbol method, IParameterSymbol parameter) =>
        IsFileType(method.ContainingType) && parameter.Type.SpecialType == SpecialType.System_String
        && (parameter.Name.Contains("path", StringComparison.OrdinalIgnoreCase) || parameter.Name.Contains("fileName", StringComparison.OrdinalIgnoreCase) || parameter.Name.Contains("dirName", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> Escapes(Compilation compilation, CancellationToken cancel)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancel.ThrowIfCancellationRequested();
            SemanticModel? model = null;
            foreach (var name in tree.GetRoot(cancel).DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Parent is UsingDirectiveSyntax or NameColonSyntax || name.Ancestors().Any(a => a is UsingDirectiveSyntax)) continue;
                string word = name.Identifier.Text;
                if (word is not ("Process" or "Environment" or "DllImport" or "LibraryImport") && !char.IsUpper(word[0])) continue;
                var symbol = (model ??= compilation.GetSemanticModel(tree)).GetSymbolInfo(name, cancel).Symbol;
                var type = symbol as INamedTypeSymbol ?? symbol?.ContainingType;
                if (type == null || SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)) continue;
                string space = type.ContainingNamespace?.ToDisplayString() ?? "";
                if (space == "System.Diagnostics" && type.Name == "Process") found.Add("other programs (Process)");
                else if (type.Name is "DllImportAttribute" or "LibraryImportAttribute") found.Add("native code (" + type.Name.Replace("Attribute", "") + ")");
                else if (Outside.FirstOrDefault(o => space == o || space.StartsWith(o + ".", StringComparison.Ordinal)) is { } road && !IsPlainType(type)) found.Add($"{type.Name} ({road})");
                // A file method passed around by name has no path here to redirect.
                else if (IsFileType(type) && symbol is IMethodSymbol { Parameters.Length: > 0 } && !IsCalled(name)) found.Add($"{type.Name}.{symbol.Name} passed by name");
            }
        }
        return found.Take(3).ToList();
    }

    private static bool IsPlainType(INamedTypeSymbol type) => type.TypeKind == TypeKind.Enum || type.Name.EndsWith("Exception", StringComparison.Ordinal);

    private static bool IsCalled(SimpleNameSyntax name) => name.Parent is InvocationExpressionSyntax || name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } m && m.Name == name
        || name.Ancestors().TakeWhile(a => a is NameSyntax or ObjectCreationExpressionSyntax).Any(a => a is ObjectCreationExpressionSyntax);
}
