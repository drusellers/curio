namespace ACM.Curio;

public sealed record CurioDropTableResult(bool Dropped, CurioTableDefinition? Table, IReadOnlyList<string> DeletedFiles);
