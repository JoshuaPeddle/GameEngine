namespace GameEngine.Core.Systems;

public readonly struct RenderFrameStats
{
    public double TotalSeconds { get; internal init; }
    public double BackgroundSeconds { get; internal init; }
    public double EntitiesSeconds { get; internal init; }
    public double LayersSeconds { get; internal init; }
    public double BloomSeconds { get; internal init; }
    public double CompositeSeconds { get; internal init; }
    public bool Accelerated { get; internal init; }
    public int EntriesDrawn { get; internal init; }
    public int AtlasBatches { get; internal init; }
    public int AtlasSprites { get; internal init; }
    public int AnimationDraws { get; internal init; }
    public int TextDraws { get; internal init; }
    public int LayerCount { get; internal init; }
    public bool BackgroundCacheHit { get; internal init; }
    public int SurfacesCreated { get; internal init; }
    public int SceneWidth { get; internal init; }
    public int SceneHeight { get; internal init; }
}

public delegate void RenderStatsHandler(in RenderFrameStats stats, ReadOnlySpan<double> layerSeconds);
