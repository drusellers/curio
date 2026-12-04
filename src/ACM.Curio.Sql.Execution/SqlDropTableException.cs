using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

public sealed class SqlDropTableException : Exception
{
    internal SqlDropTableException(Exception cause, string table, PegSpan span)
        : base($"DROP TABLE failed. No rollback was performed. {cause.Message}", cause)
    {
        Table = table; Span = span;
        var effects = cause as CurioDropTableException;
        Phase = effects?.Phase ?? "preflight"; TableId = effects?.TableId;
        DatabaseMayHaveChanged = effects?.DatabaseMayHaveChanged ?? false;
        DeletedFiles = effects?.DeletedFiles ?? Array.Empty<string>(); FailedFile = effects?.FailedFile;
    }
    public string Phase { get; }
    public string Table { get; }
    public uint? TableId { get; }
    public bool DatabaseMayHaveChanged { get; }
    public IReadOnlyList<string> DeletedFiles { get; }
    public string? FailedFile { get; }
    public PegSpan Span { get; }
}
