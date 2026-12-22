using System.Diagnostics;

namespace GameEngine.Core.Systems;

internal sealed class RenderStatsCollector
{
    private static readonly double SecondsPerTick = 1.0 / Stopwatch.Frequency;

    private double[] layerSeconds = [];
    public RenderStatsCollector? Next;
    public long BackgroundTicks;
    public long EntitiesTicks;
    public long LayersTicks;
    public long BloomTicks;
    public long CompositeTicks;
    public int EntriesDrawn;
    public int AtlasBatches;
    public int AtlasSprites;
    public int AnimationDraws;
    public int TextDraws;
    public bool BackgroundCacheHit;
    public int SurfacesCreated;
    public int SceneWidth;
    public int SceneHeight;

    public void Reset(int layerCount)
    {
        BackgroundTicks = EntitiesTicks = LayersTicks = BloomTicks = CompositeTicks = 0;
        EntriesDrawn = AtlasBatches = AtlasSprites = AnimationDraws = TextDraws = SurfacesCreated = 0;
        SceneWidth = SceneHeight = 0;
        BackgroundCacheHit = false;
        SetLayerCount(layerCount);
        Array.Clear(layerSeconds);
    }

    public void SetLayerCount(int count)
    {
        if (layerSeconds.Length != count) layerSeconds = count == 0 ? [] : new double[count];
    }

    public void RecordLayer(int index, long ticks)
    {
        layerSeconds[index] = ticks * SecondsPerTick;
        LayersTicks += ticks;
    }

    public void Report(RenderStatsHandler handler, long totalTicks, bool accelerated)
    {
        var stats = new RenderFrameStats
        {
            TotalSeconds = totalTicks * SecondsPerTick,
            BackgroundSeconds = BackgroundTicks * SecondsPerTick,
            EntitiesSeconds = EntitiesTicks * SecondsPerTick,
            LayersSeconds = LayersTicks * SecondsPerTick,
            BloomSeconds = BloomTicks * SecondsPerTick,
            CompositeSeconds = CompositeTicks * SecondsPerTick,
            Accelerated = accelerated,
            EntriesDrawn = EntriesDrawn,
            AtlasBatches = AtlasBatches,
            AtlasSprites = AtlasSprites,
            AnimationDraws = AnimationDraws,
            TextDraws = TextDraws,
            LayerCount = layerSeconds.Length,
            BackgroundCacheHit = BackgroundCacheHit,
            SurfacesCreated = SurfacesCreated,
            SceneWidth = SceneWidth,
            SceneHeight = SceneHeight
        };
        handler(in stats, layerSeconds);
    }
}
