namespace GameEngine.Editor.Graph.Runtime;

// Turns step counters into highlights. Code that runs every frame settles to a faint glow, so
// the thing that just happened stands out from the things that always happen.
public sealed class HeatMap(int sites, IReadOnlySet<int>? unmeasured = null)
{
    private const float Steady = 0.22f;
    private const double FadePerSecond = 1.9;

    private readonly int[] seen = new int[sites];
    private readonly float[] heat = new float[sites];
    private readonly float[] rate = new float[sites];

    public float this[int site] => site >= 0 && site < heat.Length ? heat[site] : 0;
    public long? Count(int site) => site >= 0 && site < seen.Length && unmeasured?.Contains(site) != true ? seen[site] : null;

    public void Update(ReadOnlySpan<int> counts, double seconds)
    {
        float fade = (float)Math.Exp(-seconds * FadePerSecond), settle = (float)Math.Min(1, seconds * 2.5);
        for (int i = 0; i < heat.Length && i < counts.Length; i++)
        {
            bool ran = counts[i] != seen[i];
            seen[i] = counts[i];
            rate[i] += ((ran ? 1 : 0) - rate[i]) * settle;
            heat[i] *= fade;
            if (ran) heat[i] = Math.Max(heat[i], rate[i] > 0.75f ? Steady : 1 - rate[i] * 0.6f);
        }
    }
}
