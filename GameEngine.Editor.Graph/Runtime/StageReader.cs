using System.Reflection;
using GameEngine.Core;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Runtime;

// Asks a running scene which stage it is in, by reading the variable the graph found in its
// code. The variable is on the scene or on an object the scene holds.
public sealed class StageReader
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly List<(StateMachine Machine, Func<object?> Read)> readers = [];

    public Scene Scene { get; }

    public StageReader(Scene scene, SceneLogic logic)
    {
        Scene = scene;
        foreach (var machine in logic.Machines)
        {
            if (Holder(scene, machine.Holder) is not { } holder) continue;
            for (var type = holder.GetType(); type != null; type = type.BaseType)
                if (type.GetField(machine.Member, Any) is { } field) { readers.Add((machine, () => field.GetValue(holder))); break; }
                else if (type.GetProperty(machine.Member, Any) is { CanRead: true } property) { readers.Add((machine, () => property.GetValue(holder))); break; }
        }
    }

    public IReadOnlySet<string> Current()
    {
        var current = new HashSet<string>();
        foreach (var (machine, read) in readers)
            if (read() is { } value && machine.Values.ToList().IndexOf(Convert.ToInt64(value)) is >= 0 and var index)
                current.Add(StateMap.NodeId(machine, machine.States[index]));
        return current;
    }

    private static object? Holder(Scene scene, string typeName)
    {
        for (var type = scene.GetType(); type != null; type = type.BaseType)
        {
            if (type.FullName == typeName) return scene;
            foreach (var field in type.GetFields(Any | BindingFlags.DeclaredOnly))
                if (field.FieldType.FullName == typeName) return field.GetValue(scene);
        }
        return null;
    }
}
