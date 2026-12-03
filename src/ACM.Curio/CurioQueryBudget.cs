using ACM.Curio.Types;

namespace ACM.Curio;

/// <summary>Per blocking buffer: row count and conservatively accounted payload bytes, not a CLR heap cap.</summary>
public sealed record CurioQueryBudget(int MaxRows = 10_000, long MaxBytes = 16 * 1024 * 1024)
{
    internal void Validate()
    {
        if (MaxRows <= 0 || MaxBytes <= 0) throw new CurioException("Query buffer row and byte budgets must be positive.");
    }
    internal long Add(CurioQueryRow row, int count, long bytes)
    {
        if (count >= MaxRows) throw new CurioException("Query buffer row budget exceeded; no external spilling is implemented.");
        long charge = 64 + 24L * row.SourceIds.Count;
        foreach (var value in row.Record.Values)
            charge += 24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) + (value is CurioValue.Text text ? 2L * text.Value.Length : 0);
        if (charge > MaxBytes - bytes) throw new CurioException("Query buffer byte budget exceeded; no external spilling is implemented.");
        return bytes + charge;
    }
}
