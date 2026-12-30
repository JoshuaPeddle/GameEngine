using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

// The step tree as indented text: everything a reader is told, in order, and nothing else.
internal static class Outline
{
    private static readonly ViewOptions Shown = new() { ShowLooks = true };

    public static string Of(SceneLogic scene, string eventId) => Of(scene.Events.Single(e => e.Id == eventId).Body);

    // The same with every linked behaviour written out under the step that leads to it.
    public static string Deep(SceneLogic scene, string eventId) => Of(scene.Events.Single(e => e.Id == eventId).Body, scene);

    public static string Of(LogicBlock block, SceneLogic? follow = null)
    {
        var inside = new HashSet<string>();
        var lines = new List<string>();
        Write(block, 0);
        return string.Join('\n', lines);

        void Line(int depth, string text) => lines.Add(new string(' ', depth * 2) + text);

        void Write(LogicBlock body, int depth)
        {
            foreach (var step in body.Steps.Where(Shown.Shows))
                switch (step)
                {
                    case ActionStep { Kind: StepKind.Code } code: Line(depth, "code: " + code.Text); break;
                    case ActionStep action:
                        Line(depth, action.Text);
                        if (follow != null && action.Target is { } target && inside.Add(target)) { Write(follow.Methods[target].Body, depth + 1); inside.Remove(target); }
                        break;
                    case GuardStep guard: Line(depth, "only if " + guard.Condition + (guard.Otherwise == null ? "" : ", otherwise " + guard.Otherwise)); break;
                    case StopStep stop: Line(depth, stop.Text); break;
                    case LoopStep loop: Line(depth, loop.Text); Write(loop.Body, depth + 1); break;
                    case CallbackStep later: Line(depth, later.Text); Write(later.Body, depth + 1); break;
                    case DecisionStep decision:
                        foreach (var branch in decision.Branches) { Line(depth, decision.Lead(branch)); Write(branch.Body, depth + 1); }
                        break;
                    case TryStep attempt:
                        Line(depth, "try"); Write(attempt.Body, depth + 1);
                        foreach (var handler in attempt.Handlers) { Line(depth, handler.Condition); Write(handler.Body, depth + 1); }
                        if (attempt.Finally != null) { Line(depth, "afterwards, even if it failed or stopped"); Write(attempt.Finally, depth + 1); }
                        break;
                }
        }
    }
}
