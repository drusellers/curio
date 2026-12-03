namespace ACM.Curio;

public sealed record CurioQueryRow
{
    public CurioQueryRow(CurioRecordId sourceId, CurioRecord record) : this([sourceId], record) { }
    public CurioQueryRow(IReadOnlyList<CurioRecordId> sourceIds, CurioRecord record)
    {
        ArgumentNullException.ThrowIfNull(sourceIds); ArgumentNullException.ThrowIfNull(record);
        if (sourceIds.Count == 0) throw new CurioException("A query row requires source lineage.");
        SourceIds = Array.AsReadOnly(sourceIds.ToArray()); Record = record;
    }
    // Compatibility for single-source callers; joins expose every contributing ID in SourceIds.
    public CurioRecordId SourceId => SourceIds[0];
    public IReadOnlyList<CurioRecordId> SourceIds { get; }
    public CurioRecord Record { get; }
    public void Deconstruct(out CurioRecordId sourceId, out CurioRecord record) { sourceId = SourceId; record = Record; }
}
