using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Bind DELETE table/predicate/parameters without reading targets. See SQL-DELETE.md.</summary>
public static class SqlDeleteBinder
{
    public static SqlDeleteCommand Bind(CurioConnection connection, SqlStatement statement,
        IEnumerable<KeyValuePair<string, CurioValue>>? parameters = null, CurioQueryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(statement);
        if (statement is not SqlDeleteStatement delete) throw new SqlBindingException("Only DELETE can be bound as a delete command", statement.Span);
        budget ??= new CurioQueryBudget();
        if (budget.MaxRows <= 0 || budget.MaxBytes <= 0) throw new SqlBindingException("DELETE capture row/byte budgets must be positive", delete.Span);
        var definition = connection.Catalog.ListTables().FirstOrDefault(table => string.Equals(table.Schema.Name, delete.Table.Text, StringComparison.OrdinalIgnoreCase))
            ?? throw new SqlBindingException($"Unknown table: {delete.Table.Text}", delete.Table.Span);
        var table = connection.OpenTable(definition.Schema.Name);
        // The scan still decodes/validates original rows and WHERE sees their full schema.
        // Project only a constant marker: execution retains physical IDs, never row payloads.
        var source = SqlSelectBinder.Bind(connection, new SqlSelectStatement(
            [new SqlSelectItem(new SqlNullExpression(delete.Span), new SqlIdentifier("_delete_target", delete.Span), delete.Span)],
            new SqlTableReference(delete.Table, null, delete.Table.Span), [], delete.Where, null, null, delete.Span), parameters);
        return new SqlDeleteCommand(table, source, budget, delete.Span, delete.Where is null);
    }
}
