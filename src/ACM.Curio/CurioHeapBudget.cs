namespace ACM.Curio;

/// <summary>Inclusive heap work limits, separate from metadata audit limits.</summary>
public sealed record CurioHeapBudget(int MaxPages = 10000, int MaxSlots = 100000, long MaxBytes = 40960000, int MaxIssues = 100);
