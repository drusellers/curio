using System.Collections.Immutable;
using ACM.Curio.Parsing;
using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Bind assignments/predicate without reading target rows. See SQL-UPDATE.md.</summary>
public static class SqlUpdateBinder
{
    public static SqlUpdateCommand Bind(CurioConnection connection, SqlStatement statement,
        IEnumerable<KeyValuePair<string, CurioValue>>? parameters = null, CurioQueryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(statement);
        if (statement is not SqlUpdateStatement update) throw Error("Only UPDATE can be bound as an update command", statement.Span);
        if (update.Assignments.IsDefaultOrEmpty || update.Assignments.Length > 64) throw Error("UPDATE requires 1..64 assignments", update.Span);
        budget ??= new CurioQueryBudget();
        if (budget.MaxRows <= 0 || budget.MaxBytes <= 0) throw Error("UPDATE capture row/byte budgets must be positive", update.Span);
        var definition = connection.Catalog.ListTables().FirstOrDefault(table => string.Equals(table.Schema.Name, update.Table.Text, StringComparison.OrdinalIgnoreCase))
            ?? throw Error($"Unknown table: {update.Table.Text}", update.Table.Span);
        var table = connection.OpenTable(definition.Schema.Name);
        var values = table.Schema.Columns.Select(column => (SqlExpression)new SqlColumnExpression(
            [new SqlIdentifier(column.Name, update.Table.Span)], update.Table.Span)).ToArray();
        var spans = Enumerable.Repeat(update.Span, values.Length).ToArray();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assignment in update.Assignments)
        {
            if (!targets.Add(assignment.Column.Text)) throw Error($"Duplicate assignment: {assignment.Column.Text}", assignment.Column.Span);
            var index = table.Schema.Columns.Select((column, position) => (column, position)).FirstOrDefault(pair =>
                string.Equals(pair.column.Name, assignment.Column.Text, StringComparison.OrdinalIgnoreCase));
            if (index.column is null) throw Error($"Unknown target column: {assignment.Column.Text}", assignment.Column.Span);
            values[index.position] = assignment.Value; spans[index.position] = assignment.Value.Span;
        }
        // A full-row projection against the original input gives simultaneous assignment semantics,
        // and reuses the SELECT binder's scopes, typed values, predicates, and parameter snapshot.
        var items = table.Schema.Columns.Select((column, index) => new SqlSelectItem(values[index],
            new SqlIdentifier(column.Name, spans[index]), spans[index])).ToImmutableArray();
        var source = SqlSelectBinder.Bind(connection, new SqlSelectStatement(items,
            new SqlTableReference(update.Table, null, update.Table.Span), [], update.Where, null, null, update.Span), parameters);
        for (var index = 0; index < source.Columns.Count; index++)
        {
            var actual = source.Columns[index]; var target = table.Schema.Columns[index];
            if (actual.Type is not null && actual.Type != target.Type) throw Error($"Assignment type does not match column {target.Name}; no implicit coercion", spans[index]);
            if (actual.Type is null && !target.IsNullable) throw Error($"Column {target.Name} does not allow null", spans[index]);
        }
        return new SqlUpdateCommand(table, source, budget, spans, update.Span, update.Where is null,
            update.Assignments.Select(assignment => assignment.Column.Text).ToArray());
    }

    static SqlBindingException Error(string message, PegSpan span) => new(message, span);
}
