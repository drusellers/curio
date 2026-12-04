namespace ACM.Curio;

/// <summary>Inclusive total work limits, not CLR memory or elapsed-time caps. See AUDIT.md.</summary>
public sealed record CurioAuditBudget(int MaxFiles = 4096, int MaxCatalogPages = 256, int MaxDefinitions = 10000);
