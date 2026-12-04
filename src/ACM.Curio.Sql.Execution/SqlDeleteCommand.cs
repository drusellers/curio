using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Single-use DELETE: capture current IDs, release reads, preflight all, then tombstone.</summary>
public sealed class SqlDeleteCommand
{
    public const int AccountedBytesPerTarget = 88;
    readonly CurioTable _table;
    readonly CurioQuery _source;
    readonly CurioQueryBudget _budget;
    readonly PegSpan _span;
    readonly SqlDeletePlan _plan;
    bool _consumed;
    internal SqlDeleteCommand(CurioTable table, CurioQuery source, CurioQueryBudget budget, PegSpan span, bool unfiltered)
    {
        _table = table; _source = source; _budget = budget; _span = span;
        _plan = new(table.Schema.Name, table.Definition.Id, unfiltered, budget, source.Explain());
    }
    public SqlDeletePlan Explain() => _plan;
    public SqlDeleteResult Execute()
    {
        if (_consumed) throw new InvalidOperationException("DELETE command is single-use; rebind deliberately and reconcile prior effects before retrying.");
        _consumed = true;
        var completed = new List<CurioRecordId>(); var targets = new List<CurioRecordId>();
        CurioRecordId? current = null; long bytes = 0;
        try
        {
            foreach (var row in _source.Execute())
            {
                current = row.SourceId;
                if (targets.Count >= _budget.MaxRows) throw new CurioException("DELETE capture row budget exceeded; no deletes or external spilling.");
                if (AccountedBytesPerTarget > _budget.MaxBytes - bytes) throw new CurioException("DELETE capture byte budget exceeded; no deletes or external spilling.");
                bytes += AccountedBytesPerTarget; targets.Add(row.SourceId);
                current = null; // A failing next source pull has no known target ID.
            }
        }
        catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlDeleteException(ex, completed, "capture", current, false, _span); }
        try { _table.ValidateDeletes(targets); }
        catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlDeleteException(ex, completed, "preflight", null, false, _span); }
        foreach (var id in targets)
        {
            try { _table.Delete(id); completed.Add(id); }
            catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlDeleteException(ex, completed, "delete", id, true, _span); }
        }
        return new SqlDeleteResult(completed);
    }

    static bool IsOperationFailure(Exception exception) => exception is CurioException or IOException or UnauthorizedAccessException
        or ObjectDisposedException or ArgumentException or NotSupportedException;
}
