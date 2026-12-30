namespace GameEngine.WorldCheck;

public enum Stage { Source, Package, Capture, Evidence }

public enum Cause { Processing, Drawing, Data, Change, Unclear }

public sealed record Reading(Stage Stage, string Layer, double X, double Sigma, double Y = 0, string? Text = null, bool Independent = false, double YearFrom = double.NaN, double YearTo = double.NaN, double Accuracy = 0, bool Direct = false, bool Alone = false, P2 Removed = default, double Trust = 1, string How = "")
{
    // Trust below 1 is for readings that may be of something else altogether; How says why, in the finding.
    // The value before a constant offset of the whole map was taken out.
    public Reading Raw => Removed == default ? this : this with { X = X + Removed.X, Y = Y + Removed.Y, Removed = default };
}

public sealed class Subject
{
    public required string Theme { get; init; }
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required P2 Position { get; init; }
    public string Name { get; init; } = "";
    public double Extent { get; init; } = 1;
    public double Along { get; init; }
    public string Street { get; set; } = "";
    public double RoadDistance { get; set; } = double.NaN;
    public double Traffic { get; set; } = 0.1;
    public double Prominence { get; set; } = 1;
    public string Stratum { get; set; } = "";
}

public sealed class Measurement
{
    public required Subject Subject { get; init; }
    public required string Quantity { get; init; }
    public string Unit { get; init; } = "m";
    public required double Tolerance { get; init; }
    public double Period { get; init; }
    public double VisiblePerUnit { get; init; } = 1;
    public double Weight { get; init; } = 1;
    public double SampleWeight { get; set; } = 1;
    public bool UpperBound { get; init; }
    public P2 Across { get; init; }
    public List<Reading> Readings { get; private set; } = [];
    internal void Replace(Reading old, Reading by) => Readings = [.. Readings.Select(r => ReferenceEquals(r, old) ? by : r)];

    public Measurement Add(Reading? reading)
    {
        if (reading is not null && (reading.Text is not null || double.IsFinite(reading.X))) Readings.Add(reading);
        return this;
    }

    public Reading? Of(Stage stage) => Readings.FirstOrDefault(r => r.Stage == stage);

    // How far a is from b: signed for plain numbers, a length for vectors, 1 for different words.
    public double Difference(Reading a, Reading b)
    {
        if (a.Text is not null && b.Text is not null) return a.Text == b.Text ? 0 : 1;
        double x = a.X - b.X;
        if (Period > 0) return x - Period * Math.Round(x / Period);
        if (UpperBound) return Math.Max(0, x);
        double y = a.Y - b.Y;
        return a.Y == 0 && b.Y == 0 && Quantity != "position" ? x : Math.Sqrt(x * x + y * y);
    }

    public double Confidence(Reading a, Reading b)
    {
        double sigma = Math.Max(1e-6, Math.Sqrt(a.Sigma * a.Sigma + b.Sigma * b.Sigma));
        if (a.Text is not null) return Difference(a, b) > 0 ? 1 - Math.Clamp(sigma, 0, 1) : 0;
        return Statistics.NormalCdf((Math.Abs(Difference(a, b)) - Tolerance) / sigma);
    }
}

public sealed class Finding
{
    public int Rank { get; set; }
    public string Theme { get; init; } = "";
    public string Quantity { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public string Street { get; init; } = "";
    public double X { get; init; }
    public double Y { get; init; }
    public string What { get; init; } = "";
    public string Problem { get; init; } = "";
    public double Error { get; init; }
    public string Unit { get; init; } = "m";
    public string GameValue { get; init; } = "";
    public string RealValue { get; init; } = "";
    public string Evidence { get; init; } = "";
    public bool Independent { get; init; }
    public Cause Cause { get; init; }
    public string Reason { get; init; } = "";
    public double Confidence { get; init; }
    public double Notice { get; init; }
    public double RoadDistance { get; init; }
    public string? Pattern { get; set; }
    public string? Place { get; set; }
    public string? Picture { get; set; }
    public string Key => FormattableString.Invariant($"{Theme}/{Quantity}/{Problem}/{Cause}");
}

public sealed class Pattern
{
    public string Id { get; init; } = "";
    public string Theme { get; init; } = "";
    public string Quantity { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Problem { get; init; } = "";
    public Cause Cause { get; init; }
    public string Evidence { get; init; } = "";
    public int Wrong { get; init; }
    public int Measured { get; init; }
    public double TypicalError { get; init; }
    public double SpreadLow { get; init; }
    public double SpreadHigh { get; init; }
    public string Unit { get; init; } = "";
    public double Notice { get; init; }
    public string What { get; init; } = "";
}

public sealed class Score
{
    public string Theme { get; init; } = "";
    public string Quantity { get; init; } = "";
    public string Compared { get; init; } = "";
    public string Against { get; init; } = "";
    public string Proves { get; init; } = "";
    public bool Independent { get; init; }
    public int Samples { get; init; }
    public double EffectiveSamples { get; init; }
    public double Tolerance { get; init; }
    public string Unit { get; init; } = "";
    public double Within { get; init; }
    public double WithinLow { get; init; }
    public double WithinHigh { get; init; }
    public double RemovedEast { get; init; }
    public double RemovedNorth { get; init; }
    public double? WithinAfterRemoval { get; init; }
    public double Bias { get; init; }
    public double BiasLow { get; init; }
    public double BiasHigh { get; init; }
    public double P90 { get; init; }
    public double MeasuringError { get; init; }
    public double Coverage { get; init; }
    public string Date { get; init; } = "";
}

public sealed class CommonShift
{
    public string Theme { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Evidence { get; init; } = "";
    public bool Independent { get; init; }
    public double East { get; init; }
    public double North { get; init; }
    public int Samples { get; init; }
    public double Tolerance { get; init; }
    public double WithinNow { get; init; }
    public double WithinAfter { get; init; }
    public string What { get; init; } = "";
}

public sealed class NamedArea
{
    public string Name { get; init; } = "";
    public double[] Box { get; init; } = [];
    internal Box Bounds => new(Box[0], Box[1], Box[2], Box[3]);
}

public sealed class AreaResult
{
    public string Name { get; init; } = "";
    public double[] Box { get; init; } = [];
    public int Findings { get; init; }
    public double Notice { get; init; }
    public Tally[] Totals { get; init; } = [];
    public Score[] Scores { get; init; } = [];
    public string[] Worst { get; init; } = [];
}
