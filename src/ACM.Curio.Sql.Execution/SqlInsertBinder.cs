using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Bind and prevalidate every VALUES row without writes. See SQL-INSERT.md.</summary>
public static class SqlInsertBinder
{
    public static SqlInsertCommand Bind(CurioConnection connection, SqlStatement statement,
        IEnumerable<KeyValuePair<string, CurioValue>>? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(statement);
        if (statement is not SqlInsertStatement insert) throw Error("Only INSERT VALUES can be bound as an insert command", statement);
        if (insert.Rows.IsDefaultOrEmpty || insert.Rows.Length > 64) throw Error("INSERT requires 1..64 VALUES rows", insert);
        var bindings = new SqlParameterBindings(parameters, statement.Span);
        var definition = connection.Catalog.ListTables().FirstOrDefault(table => string.Equals(table.Schema.Name, insert.Table.Text, StringComparison.OrdinalIgnoreCase))
            ?? throw Error($"Unknown table: {insert.Table.Text}", insert.Table);
        var table = connection.OpenTable(definition.Schema.Name);
        var schema = table.Schema;
        var positions = new List<int>();
        if (insert.Columns.IsDefaultOrEmpty)
            positions.AddRange(Enumerable.Range(0, schema.Columns.Count));
        else
        {
            if (insert.Columns.Length > 64) throw Error("INSERT supports at most 64 target columns", insert);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in insert.Columns)
            {
                if (!names.Add(name.Text)) throw Error($"Duplicate target column: {name.Text}", name);
                var position = schema.Columns.Select((column, index) => (column, index)).FirstOrDefault(pair =>
                    string.Equals(pair.column.Name, name.Text, StringComparison.OrdinalIgnoreCase));
                if (position.column is null) throw Error($"Unknown target column: {name.Text}", name);
                positions.Add(position.index);
            }
        }
        for (var index = 0; index < schema.Columns.Count; index++)
            if (!positions.Contains(index) && !schema.Columns[index].IsNullable)
                throw Error($"Omitted column {schema.Columns[index].Name} does not allow null; no defaults are supported", insert.Table);

        var rows = new List<CurioRecord>();
        foreach (var row in insert.Rows)
        {
            if (row.Values.IsDefaultOrEmpty || row.Values.Length != positions.Count)
                throw Error($"VALUES row needs exactly {positions.Count} values for its target columns", row);
            var values = Enumerable.Repeat(CurioValue.Null, schema.Columns.Count).ToArray();
            for (var index = 0; index < positions.Count; index++)
            {
                var expression = row.Values[index];
                var value = SqlValueBinder.Bind(expression, bindings).Value;
                var column = schema.Columns[positions[index]];
                if (value is CurioValue.NullValue && !column.IsNullable) throw Error($"Column {column.Name} does not allow null", expression);
                if (value is not CurioValue.NullValue && !column.Accepts(value)) throw Error($"Value type does not match column {column.Name}; no implicit coercion", expression);
                values[positions[index]] = value;
            }
            var record = new CurioRecord(values);
            try { schema.Validate(record); }
            catch (CurioException ex) { throw Error(ex.Message, row); }
            rows.Add(record);
        }
        bindings.EnsureAllUsed(statement.Span);
        // Validate deterministic index restrictions for every row, not just the first row written.
        for (var index = 0; index < rows.Count; index++)
        {
            try { table.ValidateInsert(rows[index]); }
            catch (CurioException ex) { throw Error($"INSERT preflight: {ex.Message}", insert.Rows[index]); }
        }
        return new SqlInsertCommand(table, rows.ToArray(), insert.Rows.Select(row => row.Span).ToArray());
    }

    static SqlBindingException Error(string message, SqlNode node) => new(message, node.Span);
}
