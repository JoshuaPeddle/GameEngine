using GameEngine.WorldCheck.Synthetic;

// At most three classes side by side, because several of them hold the pictures of a whole town.
[assembly: Parallelizable(ParallelScope.Fixtures), LevelOfParallelism(3)]

namespace GameEngine.WorldCheck.Tests;

public class ProofTests
{
    private static readonly Lazy<ProofReport> Result = new(() => Proof.Run(seed: 7, towns: 3));

    [TestCase("road mapped 3 m off", 0.95)]
    [TestCase("road stored 3 m too wide", 0.95)]
    [TestCase("road stored 2 m too narrow", 0.95)]
    [TestCase("road drawn 1.4 m too narrow", 0.95)]
    [TestCase("building missing from the source map", 0.75)]
    [TestCase("building lost in processing", 0.95)]
    [TestCase("building not drawn", 0.95)]
    [TestCase("building moved by 3 m", 0.95)]
    [TestCase("building drawn 2.5 m off", 0.95)]
    [TestCase("building drawn 2 m too high", 0.95)]
    [TestCase("height 2.5 m wrong", 0.95)]
    [TestCase("sloped roof stored flat", 0.9)]
    [TestCase("ridge turned by 90 degrees", 0.95)]
    [TestCase("two-height building stored with one height", 1.0)]
    [TestCase("parked vehicles stored as bushes", 0.9)]
    [TestCase("wire stored as a row of trees", 0.6)]
    [TestCase("house 4 m too high, seen in a street photo", 0.6)]
    public void PlantedErrorsAreFoundWithTheRightCause(string error, double least)
    {
        var line = Result.Value.Lines.Single(l => l.Error == error);
        Assert.Multiple(() =>
        {
            Assert.That(line.Rate, Is.GreaterThanOrEqualTo(least), "found");
            Assert.That(line.RightCause, Is.GreaterThanOrEqualTo((int)(0.95 * line.Found)), "right cause");
        });
    }

    [TestCase("road mapped 3 m off", 0.5)]
    [TestCase("road stored 3 m too wide", 0.6)]
    [TestCase("road drawn 1.4 m too narrow", 0.3)]
    [TestCase("building drawn 2 m too high", 0.3)]
    [TestCase("height 2.5 m wrong", 0.6)]
    public void MeasuredSizesAreCloseToThePlantedOnes(string error, double within) =>
        Assert.That(Result.Value.Lines.Single(l => l.Error == error).SizeError, Is.LessThanOrEqualTo(within));

    [TestCase(1, 0, 0.1)]
    [TestCase(3, 0.95, 1)]
    [TestCase(7, 0.9, 1)]
    [TestCase(12, 0.9, 1)]
    public void StreetsAreFoundHoweverFarOffTheyAreMapped(double metres, double least, double most) =>
        Assert.That(Result.Value.RoadShifts.Single(s => s.Metres == metres).Rate, Is.InRange(least, most));

    [Test]
    public void UntouchedPlacesRarelyRaiseAnAlarm()
    {
        var noisy = Result.Value.FalseAlarms.Where(f => f.Measured >= 30 && f.PerThousand > 5).Select(f => $"{f.Quantity}: {f.Alarms} of {f.Measured}, for example {f.Example}");
        Assert.That(noisy, Is.Empty);
    }

    [Test]
    public void AHouseNewerThanAnOldMapIsNotBlamedOnTheGame() =>
        Assert.That(Result.Value.FalseAlarms.Single(f => f.Quantity == "house newer than an old map").Alarms, Is.Zero);
}
