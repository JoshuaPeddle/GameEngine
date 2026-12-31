using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Building;

namespace GameEngine.Editor.Mcp;

// The doctor operation for a person at a terminal. Everyone else gets it as JSON.
internal static class DoctorCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> options)
    {
        try
        {
            await using var session = new EditorSession(SessionArguments.Parse(OperationCommand.WithAFolder(options)).Options);
            var checks = await Doctor.RunAsync(session, default);
            foreach (var check in checks)
            {
                Console.WriteLine($"{(check.Ok ? "ok     " : "missing")}  {check.Name}: {check.Detail}{(check.Ok || check.NeededFor == null ? string.Empty : $" Needed for {check.NeededFor}.")}");
                if (!check.Ok && check.Fix != null)
                    Console.WriteLine($"         {check.Fix}");
            }

            return 0;
        }
        catch (OperationException problem)
        {
            Console.Error.WriteLine(problem.Message);
            return 1;
        }
    }
}
