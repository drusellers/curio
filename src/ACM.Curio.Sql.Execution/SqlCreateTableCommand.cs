using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Single-use CREATE TABLE with current-state preflight, no rollback, and detached Explain.</summary>
public sealed class SqlCreateTableCommand
{
    readonly CurioCatalog _catalog;
    readonly SqlCreateTablePlan _plan;
    readonly PegSpan _span;
    bool _consumed;
    internal SqlCreateTableCommand(CurioCatalog catalog, CurioTableSchema schema, bool ifNotExists, uint? existingId, PegSpan span)
    { _catalog = catalog; _plan = new(schema, ifNotExists, existingId); _span = span; }

    public SqlCreateTablePlan Explain() => _plan;
    public SqlCreateTableResult Execute()
    {
        if (_consumed) throw new InvalidOperationException("CREATE TABLE command is single-use; reconcile prior effects before rebinding.");
        _consumed = true;
        CurioTableDefinition candidate;
        try
        {
            candidate = _catalog.ValidateCreateTable(_plan.Schema, _plan.IfNotExists);
            if (_catalog.ListTables().Any(table => table.Id == candidate.Id))
                return new SqlCreateTableResult(false, candidate);
        }
        catch (Exception ex) when (IsOperationFailure(ex))
        { throw new SqlCreateTableException(ex, "preflight", _plan.Schema.Name, null, false, _span); }
        try { return new SqlCreateTableResult(true, _catalog.CreateTable(_plan.Schema).Definition); }
        catch (Exception ex) when (IsOperationFailure(ex))
        { throw new SqlCreateTableException(ex, "create", _plan.Schema.Name, candidate.Id, true, _span); }
    }
    static bool IsOperationFailure(Exception ex) => ex is CurioException or IOException or UnauthorizedAccessException
        or ObjectDisposedException or ArgumentException or NotSupportedException;
}
