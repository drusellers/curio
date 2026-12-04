namespace ACM.Curio;

/// <summary>Explicit whole-file transaction bounds, not a CLR heap cap.</summary>
public sealed record CurioTransactionBudget(int MaxFiles = 1024, long MaxBytes = 64 * 1024 * 1024);
