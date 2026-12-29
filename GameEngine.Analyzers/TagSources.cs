using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace GameEngine.Analyzers;

/// <summary>Every tag the project can give an entity, or the fact that it cannot be known.</summary>
internal sealed class TagSources(EngineTypes types, Origins origins)
{
    private readonly HashSet<ISymbol> tracing = new(SymbolEqualityComparer.Default);
    private readonly List<(string Prefix, string Suffix)> assembled = [];

    public HashSet<string> Tags { get; } = new(StringComparer.Ordinal);

    /// <summary>Some tag comes from data, another project or a calculation this does not follow.</summary>
    public bool IsOpen { get; private set; }

    public void Open() => IsOpen = true;

    public bool CouldMake(string tag) => IsOpen || Tags.Contains(tag) || assembled.Any(part =>
        tag.Length >= part.Prefix.Length + part.Suffix.Length
        && tag.StartsWith(part.Prefix, StringComparison.Ordinal) && tag.EndsWith(part.Suffix, StringComparison.Ordinal));

    public void Add(IOperation value)
    {
        value = EngineTypes.Unwrap(value);
        if (value.ConstantValue.HasValue)
        {
            if (value.ConstantValue.Value is string tag) Tags.Add(tag);
            return;
        }

        if (types.IsTagOf(value, out _)) return;
        switch (value)
        {
            case IConditionalOperation { WhenFalse: { } otherwise } choice:
                Add(choice.WhenTrue);
                Add(otherwise);
                return;
            case ICoalesceOperation coalesce:
                Add(coalesce.Value);
                Add(coalesce.WhenNull);
                return;
            case ISwitchExpressionOperation choice:
                foreach (var arm in choice.Arms) Add(arm.Value);
                return;
            case IThrowOperation:
                return;
            case IInterpolatedStringOperation or IBinaryOperation { OperatorKind: BinaryOperatorKind.Add }:
                Assemble(value);
                return;
        }

        if (origins.Of(value) is not { } values)
        {
            Open();
            return;
        }

        var symbol = value.Syntax.SyntaxTree == null ? null : Reference(value);
        if (symbol != null && !tracing.Add(symbol)) return;
        foreach (var seen in values) Add(seen);
        if (symbol != null) tracing.Remove(symbol);
    }

    private void Assemble(IOperation text)
    {
        var parts = new List<string?>();
        Flatten(text, parts);
        string prefix = string.Concat(parts.TakeWhile(part => part != null));
        string suffix = string.Concat(parts.AsEnumerable().Reverse().TakeWhile(part => part != null).Reverse());
        if (prefix.Length + suffix.Length == 0) Open();
        else assembled.Add((prefix, suffix));
    }

    private static void Flatten(IOperation text, List<string?> parts)
    {
        text = EngineTypes.Unwrap(text);
        switch (text)
        {
            case { ConstantValue: { HasValue: true, Value: var constant } }:
                parts.Add(constant?.ToString() ?? string.Empty);
                break;
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } sum when sum.Type?.SpecialType == SpecialType.System_String:
                Flatten(sum.LeftOperand, parts);
                Flatten(sum.RightOperand, parts);
                break;
            case IInterpolatedStringOperation interpolated:
                foreach (var part in interpolated.Parts)
                {
                    if (part is IInterpolatedStringTextOperation { Text: var written }) Flatten(written, parts);
                    else if (part is IInterpolationOperation { FormatString: null, Alignment: null } hole) Flatten(hole.Expression, parts);
                    else parts.Add(null);
                }

                break;
            default:
                parts.Add(null);
                break;
        }
    }

    private static ISymbol? Reference(IOperation value) => value switch
    {
        ILocalReferenceOperation local => local.Local,
        IFieldReferenceOperation field => field.Field,
        IParameterReferenceOperation parameter => parameter.Parameter,
        IPropertyReferenceOperation property => property.Property,
        IInvocationOperation call => call.TargetMethod,
        _ => null
    };
}
