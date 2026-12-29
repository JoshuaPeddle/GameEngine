namespace GameEngine.WorldCheck.Tests;

public class JudgeTests
{
    private static Measurement Width(params Reading[] readings)
    {
        var m = new Measurement { Subject = new Subject { Theme = "roads", Kind = "residential", Id = "road:1/0", Position = default, RoadDistance = 0 }, Quantity = "width", Tolerance = 0.8 };
        foreach (var r in readings) m.Add(r);
        return m;
    }

    private static Reading Package(double x) => new(Stage.Package, "package", x, 0, YearFrom: 2024, YearTo: 2025);
    private static Reading Source(double x) => new(Stage.Source, "source", x, 0.2, YearFrom: 2024, YearTo: 2025);
    private static Reading Capture(double x) => new(Stage.Capture, "capture", x, 0.05);
    private static Reading Evidence(double x, string layer = "survey", double year = 2024) => new(Stage.Evidence, layer, x, 0.2, Independent: true, YearFrom: year, YearTo: year + 1);

    [Test]
    public void WhatTheGameDrawsDifferentlyFromItsPackageIsADrawingError() =>
        Assert.That(Judge.Findings(Width(Source(8.4), Package(8.4), Capture(7))).Single(), Has.Property("Cause").EqualTo(Cause.Drawing).And.Property("Error").EqualTo(-1.4).And.Property("Problem").EqualTo("too narrow"));

    [Test]
    public void APackageUnlikeItsSourceIsAProcessingError() =>
        Assert.That(Judge.Findings(Width(Source(8.4), Package(6), Capture(6), Evidence(8.4))).Single().Cause, Is.EqualTo(Cause.Processing));

    [Test]
    public void APackageTrueToAWrongSourceIsADataError()
    {
        var f = Judge.Findings(Width(Source(6), Package(6), Capture(6), Evidence(8.4))).Single();
        Assert.Multiple(() => { Assert.That(f.Cause, Is.EqualTo(Cause.Data)); Assert.That(f.Independent, Is.True); });
    }

    [Test]
    public void ADrawingThatCorrectsItsDataIsNotTheMistake() =>
        Assert.That(Judge.Findings(Width(Source(6), Package(6), Capture(8.4), Evidence(8.4))).Select(f => f.Cause), Is.EqualTo(new[] { Cause.Data }));

    [Test]
    public void ALargeShiftSeenOnOneStretchOnlyIsUnclear()
    {
        var f = Judge.Findings(Width(Package(6), Evidence(16) with { Alone = true })).Single();
        Assert.Multiple(() => { Assert.That(f.Cause, Is.EqualTo(Cause.Unclear)); Assert.That(f.Confidence, Is.LessThan(0.6)); });
    }

    [Test]
    public void OldEvidenceAloneSuggestsChange() =>
        Assert.That(Judge.Findings(Width(Source(6), Package(6), Evidence(8.4, year: 2008))).Single().Cause, Is.EqualTo(Cause.Change));

    [Test]
    public void EvidenceThatDisagreesWithItselfIsUnclear() =>
        Assert.That(Judge.Findings(Width(Package(6), Evidence(8.4), Evidence(6, "other"))).Select(f => f.Cause), Is.All.EqualTo(Cause.Unclear));

    [Test]
    public void DifferencesInsideToleranceAndNoiseAreNotReported() =>
        Assert.That(Judge.Findings(Width(Source(8.4), Package(8.4), Capture(8.1), Evidence(8.9))), Is.Empty);

    [Test]
    public void DependentEvidenceNeverCountsAsRealism()
    {
        var scores = Judge.Scores([Width(Source(8.4), Package(8.4)), Width(Source(8.4), Package(8.4), Evidence(8.4))], new Dictionary<string, Layer>(), (_, _) => 1);
        Assert.Multiple(() =>
        {
            Assert.That(scores.Single(s => s.Against == "source").Proves, Is.EqualTo("processing"));
            Assert.That(scores.Single(s => s.Against == "survey").Proves, Is.EqualTo("realism"));
        });
    }

    [Test]
    public void TheSameMistakeManyTimesBecomesOnePattern()
    {
        var measurements = Enumerable.Range(0, 20).Select(i =>
        {
            var m = new Measurement { Subject = new Subject { Theme = "roads", Kind = "residential", Id = $"road:{i}/0", Position = new P2(i * 50, 0), RoadDistance = 0 }, Quantity = "width", Tolerance = 0.8 };
            return m.Add(Package(8.4)).Add(Capture(i < 15 ? 7 : 8.4));
        }).ToList();
        var pattern = Judge.Patterns(measurements, Judge.Rank(measurements.SelectMany(Judge.Findings))).Single();
        Assert.Multiple(() => { Assert.That(pattern.Wrong, Is.EqualTo(15)); Assert.That(pattern.Measured, Is.EqualTo(20)); Assert.That(pattern.TypicalError, Is.EqualTo(-1.4).Within(0.01)); });
    }
}
