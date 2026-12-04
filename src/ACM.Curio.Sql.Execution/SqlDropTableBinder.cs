namespace ACM.Curio.Sql.Execution;

/// <summary>Bind one target identity without retirement, heap/tree reads or unlinks.</summary>
public static class SqlDropTableBinder
{
    public static SqlDropTableCommand Bind(CurioConnection connection, SqlStatement statement)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(statement);
        if (statement is not SqlDropTableStatement drop)
            throw new SqlBindingException("Only DROP TABLE can be bound as a drop command", statement.Span);
        try
        {
            var target = connection.Catalog.ValidateDropTable(drop.Table.Text, drop.IfExists);
            return new SqlDropTableCommand(connection.Catalog, drop.Table.Text, drop.IfExists, target, drop.Span);
        }
        catch (Exception ex) when (ex is CurioException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw new SqlBindingException(ex.Message, drop.Table.Span); }
    }
}
