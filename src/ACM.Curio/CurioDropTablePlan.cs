using ACM.Curio.Indexes;

namespace ACM.Curio;

/// <summary>Owned identities/relative files only, not a reservation or future I/O certificate.</summary>
public sealed record CurioDropTablePlan(CurioTableDefinition Table, IReadOnlyList<CurioIndexDefinition> Indexes, IReadOnlyList<string> Files);
