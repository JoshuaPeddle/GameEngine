using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace GameEngine.Analyzers;

internal static class OperationOrder
{
    /// <summary>Written earlier, or in the same loop, and not on the other side of the same if.</summary>
    public static bool CanComeBefore(this IOperation first, IOperation second)
    {
        var above = Ancestors(second).ToList();
        IOperation below = first;
        foreach (var ancestor in Ancestors(first))
        {
            int shared = above.IndexOf(ancestor);
            if (shared < 0)
            {
                below = ancestor;
                continue;
            }

            var other = shared == 0 ? second : above[shared - 1];
            if (above.Skip(shared).Any(operation => operation is ILoopOperation)) return true;
            if (ancestor is IConditionalOperation choice && below != choice.Condition && other != choice.Condition && below != other) return false;
            if (ancestor is ISwitchOperation or ISwitchExpressionOperation && below != other) return false;
            break;
        }

        return first.Syntax.SpanStart < second.Syntax.SpanStart;
    }

    private static IEnumerable<IOperation> Ancestors(IOperation operation)
    {
        for (var current = operation.Parent; current != null; current = current.Parent) yield return current;
    }
}
