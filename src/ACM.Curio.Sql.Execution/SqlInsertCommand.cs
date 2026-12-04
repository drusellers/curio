using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Single-use, captured INSERT command. Caller owns the connection; no transaction or rollback.</summary>
public sealed class SqlInsertCommand
{
    readonly CurioTable _table;
    readonly CurioRecord[] _rows;
    readonly PegSpan[] _spans;
    readonly SqlInsertPlan _plan;
    bool _consumed;
    internal SqlInsertCommand(CurioTable table, CurioRecord[] rows, PegSpan[] spans)
    {
        _table = table; _rows = rows.ToArray(); _spans = spans.ToArray();
        _plan = new(table.Schema.Name, table.Definition.Id, rows.Length, Array.AsReadOnly(table.Schema.Columns.Select(column =>
            new CurioResultColumn(column.Name, column.Type, column.IsNullable)).ToArray()));
    }
    public SqlInsertPlan Explain() => _plan;

    /// <summary>Any invocation consumes this command, including preflight/closed-connection failures.
    /// Rebind intentionally for another attempt; retries can duplicate already-written data.</summary>
    public SqlInsertResult Execute()
    {
        if (_consumed) throw new InvalidOperationException("INSERT command is single-use; bind a new command and reconcile prior effects before retrying.");
        _consumed = true;
        var completed = new List<CurioRecordId>();
        // Indexes/ownership may have changed since binding. Recheck the entire statement before writes.
        for (var index = 0; index < _rows.Length; index++)
        {
            try { _table.ValidateInsert(_rows[index]); }
            catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlInsertException(ex, completed, index, false, _spans[index]); }
        }
        for (var index = 0; index < _rows.Length; index++)
        {
            try { completed.Add(_table.Insert(_rows[index])); }
            catch (Exception ex) when (IsOperationFailure(ex)) { throw new SqlInsertException(ex, completed, index, true, _spans[index]); }
        }
        return new SqlInsertResult(completed);
    }

    static bool IsOperationFailure(Exception exception) => exception is CurioException or IOException or UnauthorizedAccessException
        or ObjectDisposedException or ArgumentException or NotSupportedException;
}
