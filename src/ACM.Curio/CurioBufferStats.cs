namespace ACM.Curio;

public sealed record CurioBufferStats(long Hits, long Misses, long Reads, long Writes, long Evictions,
    int Frames, int DirtyFrames, int PinnedFrames, int Capacity);
