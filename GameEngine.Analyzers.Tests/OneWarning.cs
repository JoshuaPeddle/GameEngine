using NUnit.Framework.Constraints;

namespace GameEngine.Analyzers.Tests;

internal static class OneWarning
{
    extension(Is)
    {
        /// <summary>A single warning that starts and reads like this.</summary>
        public static IResolveConstraint One(string start, params string[] fragments)
        {
            Constraint constraint = Has.Length.EqualTo(1).And.All.StartsWith(start);
            foreach (string fragment in fragments) constraint = constraint.And.All.Contain(fragment);
            return constraint;
        }
    }
}
