using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Conservative DDL effects, not a catalog/heap recovery certificate.</summary>
public sealed class SqlCreateTableException : Exception
{
    internal SqlCreateTableException(Exception cause, string phase, string table, uint? candidateTableId, bool attempted, PegSpan span)
        : base($"CREATE TABLE failed during {phase}. {(attempted ? "Catalog/heap files or metadata may have changed." : "No creation was attempted.")} No rollback was performed. {cause.Message}", cause)
    { Phase = phase; Table = table; CandidateTableId = candidateTableId; DatabaseMayHaveChanged = attempted; Span = span; }
    public string Phase { get; }
    public string Table { get; }
    public uint? CandidateTableId { get; }
    public bool DatabaseMayHaveChanged { get; }
    public PegSpan Span { get; }
}
