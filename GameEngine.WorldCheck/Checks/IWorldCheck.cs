namespace GameEngine.WorldCheck.Checks;

public interface IWorldCheck
{
    string Theme { get; }
    IEnumerable<Measurement> Run(CheckContext c);
}
