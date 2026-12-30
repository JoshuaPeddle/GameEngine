using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace GameEngine.Editor.Graph.Extraction;

internal enum Runs { Operator, Conversion, Read, Write, Finish, Next, Text, Fill, Listen, Split, First, Last, Piece, Pieces, Until, Perhaps, End, Library, Unknown }

// Code that runs at a place in the source where no call to it is written. `Method` is null when
// even the compiler does not know what will run.
internal sealed record ImplicitCall(Runs Kind, IMethodSymbol? Method, ITypeSymbol? On, SyntaxNode Written, string? Limit = null);

// Setters, operators, conversions, disposal, enumeration, text from objects: the compiler
// calls all of these for the author. This asks the compiler for the list, so nothing depends on
// the reader knowing every way C# has of hiding a call.
internal sealed class ImplicitCalls(CodeModel code, Sequences sequences)
{
    private readonly Dictionary<SyntaxNode, Dictionary<SyntaxNode, List<ImplicitCall>>> members = [];
    private readonly Dictionary<ITypeSymbol, IReadOnlyList<IMethodSymbol>> hooks = new(SymbolEqualityComparer.Default);

    // What runs unseen at this expression or statement itself, not in the parts it is made of.
    public IReadOnlyList<ImplicitCall> At(SyntaxNode node)
    {
        if (node is not (ExpressionSyntax or StatementSyntax or ConstructorInitializerSyntax)) return [];
        var member = node.FirstAncestorOrSelf<SyntaxNode>(n => n is MemberDeclarationSyntax);
        if (member == null) return [];
        if (!members.TryGetValue(member, out var known)) members[member] = known = Read(member);
        return known.TryGetValue(node, out var here) ? here : [];
    }

    private Dictionary<SyntaxNode, List<ImplicitCall>> Read(SyntaxNode member)
    {
        var found = new Dictionary<SyntaxNode, List<ImplicitCall>>();
        // By the time a type's own code runs, its first use is behind it.
        var inside = member.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } type ? (code.Declared(type) as INamedTypeSymbol)?.OriginalDefinition : null;
        var covered = new HashSet<SyntaxNode>();
        foreach (var node in member.DescendantNodesAndSelf(n => !covered.Contains(n) && (n == member || n is not MemberDeclarationSyntax)))
            if (code.Operation(node) is { } operation && covered.Add(node))
                foreach (var part in operation.DescendantsAndSelf()) Visit(part);
        return found;

        void Add(IOperation at, Runs kind, IMethodSymbol? method, ITypeSymbol? on = null)
        {
            if (kind != Runs.Unknown && (method == null || !code.IsOwn(method) && kind != Runs.Library)) return;
            var anchor = Anchor(at.Syntax);
            if (!found.TryGetValue(anchor, out var list)) found[anchor] = list = [];
            var call = new ImplicitCall(kind, method, on, at.Syntax);
            if (!list.Contains(call)) list.Add(call);
        }

        // Asking a sequence for values runs the method that makes them.
        void Ask(IOperation at, IOperation? given, Runs kind)
        {
            while (given is IConversionOperation { IsImplicit: true } c) given = c.Operand;
            if (given?.Syntax is not ExpressionSyntax value) return;
            var (held, open) = sequences.Of(value);
            var anchor = Anchor(at.Syntax);
            if (held.Count == 0 && !(open && sequences.Any)) return;
            if (!found.TryGetValue(anchor, out var list)) found[anchor] = list = [];
            foreach (var one in held.Where(h => !list.Any(l => l.Kind == kind && SymbolEqualityComparer.Default.Equals(l.Method, h.Method)))) if (kind != Runs.End || sequences.HasAfterwards(one.Method)) list.Add(new ImplicitCall(kind, one.Method, null, value, one.Limit));
            if (open && kind != Runs.End) list.Add(new ImplicitCall(kind, null, null, value));
        }

        void Visit(IOperation operation)
        {
            var used = operation switch
            {
                IMemberReferenceOperation { Member: { IsStatic: true } member } when member is not IFieldSymbol { IsConst: true } => member.ContainingType,
                IInvocationOperation { TargetMethod: { IsStatic: true, MethodKind: MethodKind.Ordinary } called } => called.ContainingType,
                IObjectCreationOperation { Type: INamedTypeSymbol made } => made,
                _ => null
            };
            if (used is { StaticConstructors: [var start, ..] } && !SymbolEqualityComparer.Default.Equals(used.OriginalDefinition, inside)) Add(operation, Runs.First, start.OriginalDefinition);
            switch (operation)
            {
                case IBinaryOperation b:
                    Add(b, Runs.Operator, b.OperatorMethod);
                    if (b.OperatorKind == BinaryOperatorKind.Add && b.Type?.SpecialType == SpecialType.System_String) { Said(b.LeftOperand); Said(b.RightOperand); }
                    if (IsDynamic(b.LeftOperand) || IsDynamic(b.RightOperand)) Add(b, Runs.Unknown, null);
                    break;
                case IUnaryOperation u: Add(u, Runs.Operator, u.OperatorMethod); break;
                case IIncrementOrDecrementOperation i: Add(i, Runs.Operator, i.OperatorMethod); break;
                case ICompoundAssignmentOperation c:
                    Add(c, Runs.Operator, c.OperatorMethod);
                    Add(c, Runs.Conversion, c.InConversion.MethodSymbol);
                    Add(c, Runs.Conversion, c.OutConversion.MethodSymbol);
                    if (c.Type?.SpecialType == SpecialType.System_String) Said(c.Value);
                    break;
                case IConversionOperation c: Add(c, Runs.Conversion, c.OperatorMethod); break;
                case IArgumentOperation a: Add(a, Runs.Conversion, a.InConversion.MethodSymbol); Add(a, Runs.Conversion, a.OutConversion.MethodSymbol); break;
                case ICoalesceOperation c: Add(c, Runs.Conversion, c.ValueConversion.MethodSymbol); break;
                case IUsingOperation u: Finished(u, u.Resources, u.IsAsynchronous); break;
                case IUsingDeclarationOperation u: Finished(u, u.DeclarationGroup, u.IsAsynchronous); break;
                case IForEachLoopOperation { Syntax: CommonForEachStatementSyntax loop } each: 
                    Enumerated(each, loop);
                    Ask(each, each.Collection, Runs.Piece);
                    if ((Exits.Of(loop.Statement) & (Leaves.Loop | Leaves.Behaviour)) != 0) Ask(each, each.Collection, Runs.End);
                    break;
                case ISpreadOperation spread: Ask(spread, spread.Operand, Runs.Pieces); break;
                case IDeconstructionAssignmentOperation { Syntax: AssignmentExpressionSyntax split } d: Taken(d, code.Deconstruction(split)); break;
                case IInterpolationOperation i: Said(i.Expression); break;
                case IEventAssignmentOperation { EventReference: IEventReferenceOperation { Event: var signal } } e: Add(e, Runs.Listen, e.Adds ? signal.AddMethod : signal.RemoveMethod); break;
                case IPropertyReferenceOperation p when p.Syntax is not (IdentifierNameSyntax or MemberAccessExpressionSyntax) || p.Parent is IMemberInitializerOperation or IPropertySubpatternOperation || IsFilledIn(p): Property(p); break;
                case IImplicitIndexerReferenceOperation i:
                    if (i.LengthSymbol is IPropertySymbol { GetMethod: { } length }) Add(i, Runs.Read, length);
                    Add(i, Runs.Read, i.IndexerSymbol as IMethodSymbol ?? (i.IndexerSymbol as IPropertySymbol)?.GetMethod);
                    break;
                case IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol taken } r: Add(r, Runs.Split, taken); break;
                case IListPatternOperation l:
                    Add(l, Runs.Read, (l.LengthSymbol as IPropertySymbol)?.GetMethod);
                    Add(l, Runs.Read, (l.IndexerSymbol as IPropertySymbol)?.GetMethod);
                    break;
                case ICollectionExpressionOperation c:
                    Add(c, Runs.Fill, c.ConstructMethod);
                    if (c.Type is INamedTypeSymbol filled && code.IsOwn(filled)) foreach (var add in filled.GetMembers("Add").OfType<IMethodSymbol>()) Add(c, Runs.Fill, add);
                    break;
                case IWithOperation w: Add(w, Runs.Fill, w.CloneMethod); break;
                case IAwaitOperation { Syntax: AwaitExpressionSyntax waits } a:
                    var info = code.Awaited(waits);
                    Add(a, Runs.Next, info.GetAwaiterMethod); Add(a, Runs.Next, info.IsCompletedProperty?.GetMethod); Add(a, Runs.Next, info.GetResultMethod);
                    break;
                case IInvocationOperation call when call.Syntax is not InvocationExpressionSyntax: Add(call, Runs.Fill, call.TargetMethod); break;
                case IInvocationOperation { TargetMethod.Name: "Dispose" or "DisposeAsync", Instance: { } done } call when done.Syntax is ExpressionSyntax over && Sequences.IsSequence(code.Type(over)): Ask(call, done, Runs.End); break;
                case IInvocationOperation { TargetMethod.Name: "MoveNext" or "MoveNextAsync", Instance: { } run } call when Sequences.IsSequence(call.TargetMethod.ContainingType) || call.TargetMethod.ContainingType.ToDisplayString() == "System.Collections.IEnumerator": Ask(call, run, Runs.Piece); break;
                case IInvocationOperation call:
                    if (!code.IsOwn(call.TargetMethod) && call.TargetMethod.MethodKind != MethodKind.DelegateInvoke) Consumed(call, call.TargetMethod, call.Arguments);
                    Asked(call, call.TargetMethod, call.Arguments.Select(a => a.Value.Type).Append(call.Instance?.Type)); break;
                case IObjectCreationOperation { Constructor: { } made } o:
                    if (o.Syntax is not BaseObjectCreationExpressionSyntax) Add(o, Runs.Fill, made);
                    for (var kind = made.ContainingType; kind != null && code.IsOwn(kind); kind = kind.BaseType) Add(o, Runs.Last, kind.GetMembers().OfType<IMethodSymbol>().FirstOrDefault(m => m.MethodKind == MethodKind.Destructor)?.OriginalDefinition);
                    if (!code.IsOwn(made)) Consumed(o, made, o.Arguments);
                    Asked(o, made, o.Arguments.Select(a => a.Value.Type).Append(o.Type));
                    break;
                case IDynamicInvocationOperation or IDynamicObjectCreationOperation or IDynamicIndexerAccessOperation or IDynamicMemberReferenceOperation or IFunctionPointerInvocationOperation or ITranslatedQueryOperation { Syntax: null }:
                    Add(operation, Runs.Unknown, null);
                    break;
            }
        }

        void Consumed(IOperation at, IMethodSymbol target, IEnumerable<IArgumentOperation> given)
        {
            bool linq = target.ContainingType.ToDisplayString() is "System.Linq.Enumerable" or "System.Linq.AsyncEnumerable";
            if (linq && Sequences.IsLazy(target)) return;
            var kind = linq && target.Name is "First" or "FirstOrDefault" or "Any" or "All" or "Contains" or "ElementAt" or "ElementAtOrDefault" or "Single" or "SingleOrDefault" or "SequenceEqual" ? Runs.Until
                : linq || KnownCalls.Kind(target) is KnownCall.Pure or KnownCall.Mutation || target.MethodKind == MethodKind.Constructor && KnownCalls.IsPlainValue(target.ContainingType) ? Runs.Pieces : Runs.Perhaps;
            // `list.Add(wave)` only keeps it; `list.AddRange(wave)` goes through it.
            foreach (var argument in given) if (argument.Parameter?.OriginalDefinition.Type is { } wanted && (Sequences.IsSequence(wanted) || kind == Runs.Perhaps && Sequences.IsSequence(argument.Value.Type))) Ask(at, argument.Value, kind);
        }

        void Property(IPropertyReferenceOperation p)
        {
            bool writes = p.Parent is IAssignmentOperation set && set.Target == p, both = p.Parent is ICompoundAssignmentOperation or IIncrementOrDecrementOperation or ICoalesceAssignmentOperation;
            if (!writes || both) Add(p, Runs.Read, p.Property.GetMethod, p.Instance?.Type);
            // An assignment written out is read with its own words; one inside braces is only seen here.
            if (writes && IsFilledIn(p)) Add(p, Runs.Write, p.Property.SetMethod, p.Instance?.Type);
        }

        void Said(IOperation value)
        {
            while (value is IConversionOperation { IsImplicit: true } c) value = c.Operand;
            if (value.Type is INamedTypeSymbol own && code.IsOwn(own))
                foreach (var target in code.Implementations(code.Object("ToString"), own)) Add(value, Runs.Text, target, own);
        }

        void Finished(IOperation at, IOperation resources, bool later)
        {
            IEnumerable<ITypeSymbol?> types = resources is IVariableDeclarationGroupOperation group ? group.Declarations.SelectMany(d => d.Declarators).Select(d => (ITypeSymbol?)d.Symbol.Type) : new[] { resources.Type };
            var held = resources is IVariableDeclarationGroupOperation several ? several.Declarations.SelectMany(d => d.Declarators).Select(d => d.Initializer?.Value ?? d.GetVariableInitializer()?.Value) : [resources];
            foreach (var one in held) if (one != null && Sequences.IsSequence(one.Syntax is ExpressionSyntax e ? code.Type(e) : one.Type)) Ask(at, one, Runs.End);
            foreach (var type in types.OfType<ITypeSymbol>())
                foreach (var target in code.Disposers(type, later)) Add(at, Runs.Finish, target, type);
        }

        void Enumerated(IOperation at, CommonForEachStatementSyntax loop)
        {
            var info = code.Enumeration(loop);
            Add(at, info.GetEnumeratorMethod is { } pieces && code.IsIterator(pieces) ? Runs.Piece : Runs.Next, info.GetEnumeratorMethod); Add(at, Runs.Next, info.MoveNextMethod); Add(at, Runs.Next, info.CurrentProperty?.GetMethod); Add(at, Runs.Next, info.DisposeMethod);
            Add(at, Runs.Conversion, info.ElementConversion.MethodSymbol); Add(at, Runs.Conversion, info.CurrentConversion.MethodSymbol);
        }

        void Taken(IOperation at, DeconstructionInfo info)
        {
            Add(at, Runs.Split, info.Method);
            Add(at, Runs.Conversion, info.Conversion?.MethodSymbol);
            foreach (var inner in info.Nested) Taken(at, inner);
        }

        // Library code that is handed the game's own objects may call back into them.
        void Asked(IOperation at, IMethodSymbol target, IEnumerable<ITypeSymbol?> given)
        {
            if (code.IsOwn(target) || CodeModel.InEngine(target) || target.MethodKind == MethodKind.DelegateInvoke) return;
            bool plain = KnownCalls.Kind(target) is KnownCall.Pure or KnownCall.Mutation;
            foreach (var type in given.Concat(target.TypeArguments).OfType<ITypeSymbol>().SelectMany(Inner).Distinct(SymbolEqualityComparer.Default).OfType<ITypeSymbol>())
                foreach (var hook in Hooks(type).Where(h => !plain || h.Name is "Equals" or "GetHashCode" or "CompareTo" or "Compare" || h.Name == "ToString" && target.Name is "Concat" or "Join" or "Format" or "ToString" or "Append")) Add(at, Runs.Library, hook, type);
        }
    }

    private static bool IsDynamic(IOperation value) => value.Type?.TypeKind == TypeKind.Dynamic || value is IConversionOperation { Operand.Type.TypeKind: TypeKind.Dynamic };

    private static bool IsFilledIn(IPropertyReferenceOperation p) => p.Parent is IAssignmentOperation { Parent: IObjectOrCollectionInitializerOperation } set && set.Target == p;

    private static IEnumerable<ITypeSymbol> Inner(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol list => Inner(list.ElementType),
        INamedTypeSymbol { TypeKind: not TypeKind.Delegate } named => named.TypeArguments.SelectMany(Inner).Prepend(named),
        _ => [type]
    };

    // The members of an own type that library code knows how to call.
    private IReadOnlyList<IMethodSymbol> Hooks(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } named || !code.IsOwn(named)) return [];
        named = named.OriginalDefinition;
        if (hooks.TryGetValue(named, out var known)) return known;
        var contracts = named.AllInterfaces.Where(i => !code.IsOwn(i) && !CodeModel.InEngine(i)).SelectMany(i => i.GetMembers().OfType<IMethodSymbol>())
            .Select(m => named.FindImplementationForInterfaceMember(m) as IMethodSymbol).OfType<IMethodSymbol>();
        var overrides = named.GetMembers().OfType<IMethodSymbol>().Where(m => m.IsOverride && Root(m) is { } root && !code.IsOwn(root) && !CodeModel.InEngine(root));
        return hooks[named] = contracts.Concat(overrides).Where(m => code.IsOwn(m) && CodeModel.BodyOf(m) != null).Distinct<IMethodSymbol>(SymbolEqualityComparer.Default).ToList();

        static IMethodSymbol Root(IMethodSymbol method) { while (method.OverriddenMethod is { } above) method = above; return method; }
    }

    // The smallest expression or statement around a place, leaving out patterns and types.
    private static SyntaxNode Anchor(SyntaxNode node)
    {
        var pattern = node.AncestorsAndSelf().TakeWhile(n => n is not StatementSyntax).LastOrDefault(n => n is PatternSyntax or SubpatternSyntax);
        for (SyntaxNode? at = pattern?.Parent ?? node; at != null; at = at.Parent)
            if (at is ExpressionSyntax and not TypeSyntax or IdentifierNameSyntax or StatementSyntax or ConstructorInitializerSyntax) return at;
        return node;
    }
}
