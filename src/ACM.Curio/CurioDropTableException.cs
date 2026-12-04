namespace ACM.Curio;

/// <summary>Partial metadata/unlink effects; the attempted table is quarantined on this connection.</summary>
public sealed class CurioDropTableException : Exception
{
    internal CurioDropTableException(Exception cause, string phase, uint tableId, IEnumerable<string> deletedFiles, string? failedFile)
        : base($"DROP TABLE failed during {phase}; metadata/files may have changed. No rollback. {cause.Message}", cause)
    { Phase = phase; TableId = tableId; DeletedFiles = Array.AsReadOnly(deletedFiles.ToArray()); FailedFile = failedFile; }
    public string Phase { get; }
    public uint TableId { get; }
    public IReadOnlyList<string> DeletedFiles { get; }
    public string? FailedFile { get; }
    public bool DatabaseMayHaveChanged => true;
}
