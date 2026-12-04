using ACM.Curio.Parsing;
using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Single-use UPDATE: capture current targets/replacements, release reads, preflight, then write.</summary>
public sealed class SqlUpdateCommand
{
    readonly CurioTable _table;
    readonly CurioQuery _source;
    readonly CurioQueryBudget _budget;
    readonly PegSpan[] _valueSpans;
    readonly PegSpan _span;
    readonly SqlUpdatePlan _plan;
    bool _consumed;
    internal SqlUpdateCommand(CurioTable table, CurioQuery source, CurioQueryBudget budget, PegSpan[] valueSpans,
        PegSpan span, bool unfiltered, string[] assignments)
    {
        _table = table; _source = source; _budget = budget; _valueSpans = valueSpans.ToArray(); _span = span;
        _plan = new(table.Schema.Name, table.Definition.Id, Array.AsReadOnly(assignments.ToArray()), unfiltered, budget, source.Explain());
    }
    public SqlUpdatePlan Explain() => _plan;
    public SqlUpdateResult Execute()
    {
        if (_consumed) throw new InvalidOperationException("UPDATE command is single-use; rebind deliberately and reconcile prior effects before retrying.");
        _consumed = true;
        var completed = new List<CurioRecordId>();
        var replacements = new List<CurioTableRow>();
        CurioRecordId? current = null; var errorSpan = _span; long bytes = 0;
        try
        {
            foreach (var row in _source.Execute())
            {
                current = row.SourceId;
                for (var index = 0; index < row.Record.Values.Count; index++)
                {
                    if (row.Record.Values[index] is CurioValue.NullValue && !_table.Schema.Columns[index].IsNullable)
                    { errorSpan = _valueSpans[index]; throw new CurioException($"Column {_table.Schema.Columns[index].Name} does not allow null."); }
                }
                _table.Schema.Validate(row.Record);
                if (replacements.Count >= _budget.MaxRows) throw new CurioException("UPDATE capture row budget exceeded; no writes or external spilling.");
                long charge = 64 + 24; // Retained row plus one physical record ID.
                foreach (var value in row.Record.Values)
                    charge += 24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) + (value is CurioValue.Text text ? 2L * text.Value.Length : 0);
                if (charge > _budget.MaxBytes - bytes) throw new CurioException("UPDATE capture byte budget exceeded; no writes or external spilling.");
                bytes += charge;
                replacements.Add(new CurioTableRow(row.SourceId, row.Record));
                current = null; // A failure on the next source pull has no known failing row ID.
            }
        }
        catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlUpdateException(ex, completed, "capture", current, false, errorSpan); }
        // The foreach has disposed the read cursor, including on error. Simulate the whole batch
        // before publishing any page, so growth of several targets on one page is checked together.
        try { _table.ValidateUpdates(replacements); }
        catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlUpdateException(ex, completed, "preflight", null, false, _span); }
        foreach (var row in replacements)
        {
            try { _table.Update(row.Id, row.Record); completed.Add(row.Id); }
            catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlUpdateException(ex, completed, "update", row.Id, true, _span); }
        }
        return new SqlUpdateResult(completed);
    }

    static bool IsOperationFailure(Exception exception) => exception is CurioException or IOException or UnauthorizedAccessException
        or ObjectDisposedException or ArgumentException or NotSupportedException;
}
