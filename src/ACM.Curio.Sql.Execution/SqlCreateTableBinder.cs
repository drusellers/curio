using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Bind CREATE TABLE without creating catalog/heap files or reserving an ID.</summary>
public static class SqlCreateTableBinder
{
    public static SqlCreateTableCommand Bind(CurioConnection connection, SqlStatement statement)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(statement);
        if (statement is not SqlCreateTableStatement create)
            throw new SqlBindingException("Only CREATE TABLE can be bound as a create command", statement.Span);
        try { CurioTableSchema.ValidateName(create.Table.Text); }
        catch (ArgumentException ex) { throw new SqlBindingException(ex.Message, create.Table.Span); }
        catch (CurioException ex) { throw new SqlBindingException(ex.Message, create.Table.Span); }
        if (create.Columns.IsDefaultOrEmpty || create.Columns.Length > CurioTableSchema.MaxColumns)
            throw new SqlBindingException("CREATE TABLE needs between 1 and 64 columns", create.Span);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new List<CurioColumn>();
        foreach (var column in create.Columns)
        {
            try { CurioTableSchema.ValidateName(column.Name.Text); }
            catch (ArgumentException ex) { throw new SqlBindingException(ex.Message, column.Name.Span); }
            catch (CurioException ex) { throw new SqlBindingException(ex.Message, column.Name.Span); }
            if (!names.Add(column.Name.Text)) throw new SqlBindingException($"Duplicate column name: {column.Name.Text}", column.Name.Span);
            var type = column.Type switch
            {
                SqlDataType.Int64 => CurioColumnType.Int64,
                SqlDataType.Text => CurioColumnType.Text,
                SqlDataType.DateTime => CurioColumnType.DateTime,
                SqlDataType.DateTimeZ => CurioColumnType.DateTimeZ,
                SqlDataType.Duration => CurioColumnType.Duration,
                _ => throw new SqlBindingException("Unsupported column type", column.Span),
            };
            if (!Enum.IsDefined(column.Nullability)) throw new SqlBindingException("Unsupported nullability", column.Span);
            // SQL defaults to nullable; the low-level CurioColumn default remains NOT NULL.
            columns.Add(new CurioColumn(column.Name.Text, type, column.Nullability != SqlNullability.NotNull));
        }
        var schema = new CurioTableSchema(create.Table.Text, columns.ToArray());
        CurioTableDefinition? existing;
        try
        {
            existing = connection.Catalog.ListTables().FirstOrDefault(table =>
                string.Equals(table.Schema.Name, schema.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && !create.IfNotExists)
                throw new SqlBindingException($"Table already exists: {schema.Name}", create.Table.Span);
            connection.Catalog.ValidateCreateTable(schema, create.IfNotExists);
        }
        catch (Exception ex) when (ex is CurioException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw new SqlBindingException(ex.Message, create.Span); }
        return new SqlCreateTableCommand(connection.Catalog, schema, create.IfNotExists, existing?.Id, create.Span);
    }
}
