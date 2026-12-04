using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Single-use, identity-bound DROP. A replacement with the same name is never substituted.</summary>
public sealed class SqlDropTableCommand
{
    readonly CurioCatalog _catalog;
    readonly SqlDropTablePlan _plan;
    readonly PegSpan _span;
    bool _consumed;
    internal SqlDropTableCommand(CurioCatalog catalog, string name, bool ifExists, CurioDropTablePlan? target, PegSpan span)
    { _catalog = catalog; _plan = new(name, ifExists, target); _span = span; }
    public SqlDropTablePlan Explain() => _plan;
    public CurioDropTableResult Execute()
    {
        if (_consumed) throw new InvalidOperationException("DROP TABLE command is single-use; reconcile prior effects before rebinding.");
        _consumed = true;
        try
        {
            var current = _catalog.ValidateDropTable(_plan.Table, _plan.IfExists);
            if (current is not null && current.Table.Id != _plan.Target?.Table.Id)
                throw new CurioException("DROP target identity changed since binding; rebind deliberately.");
            return _catalog.DropTable(_plan.Table, _plan.IfExists);
        }
        catch (Exception ex) when (ex is CurioDropTableException or CurioException or IOException or UnauthorizedAccessException
            or ObjectDisposedException or ArgumentException or NotSupportedException)
        { throw new SqlDropTableException(ex, _plan.Table, _span); }
    }
}
