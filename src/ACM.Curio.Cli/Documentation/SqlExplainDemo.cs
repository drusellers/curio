using System.Data.Common;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Cli.Documentation;

/// <summary>Fixed empty demo tables, never a caller-selected catalog or query execution surface.</summary>
internal static class SqlExplainDemo
{
    static readonly CurioTableSchema[] Schemas =
    [
        new("people", new CurioColumn("id", CurioColumnType.Int64), new CurioColumn("score", CurioColumnType.Int64, true),
            new CurioColumn("name", CurioColumnType.Text, true)),
        new("items", new CurioColumn("owner", CurioColumnType.Int64), new CurioColumn("item", CurioColumnType.Text)),
        new("events", new CurioColumn("id", CurioColumnType.Int64), new CurioColumn("description", CurioColumnType.Text, true),
            new CurioColumn("local", CurioColumnType.DateTime, true), new CurioColumn("instant", CurioColumnType.DateTimeZ, true),
            new CurioColumn("elapsed", CurioColumnType.Duration, true)),
    ];

    internal static object DescribeSchema() => new
    {
        tables = Schemas.Select(schema => new { name = schema.Name, columns = Columns(schema.Columns) }).ToArray(),
    };

    internal static object Explain(SqlStatement statement, CancellationToken cancellation)
    {
        // Reject mutation syntax before creating even the isolated demo catalog.
        if (statement is not SqlSelectStatement)
            throw new SqlBindingException("Only SELECT can be explained in the docs playground; nothing was executed", statement.Span);
        cancellation.ThrowIfCancellationRequested();
        var directory = Directory.CreateTempSubdirectory("curio-docs-explain-");
        try
        {
            using var connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = directory.FullName }.ConnectionString, bufferPages: 1);
            foreach (var schema in Schemas)
            {
                cancellation.ThrowIfCancellationRequested();
                connection.Catalog.CreateTable(schema);
            }
            cancellation.ThrowIfCancellationRequested();
            var query = SqlSelectBinder.Bind(connection, statement);
            cancellation.ThrowIfCancellationRequested();
            // Only immutable metadata escapes; never call Execute or return a live connection/plan.
            return new { plan = DemoPlan(query.Explain(), directory.FullName), columns = query.Columns.Select(column => new
            { name = column.Name, type = column.Type?.ToString().ToLowerInvariant(), nullable = column.IsNullable }).ToArray() };
        }
        finally { directory.Delete(recursive: true); }
    }

    static CurioQueryPlan DemoPlan(CurioQueryPlan plan, string directory) => new(plan.Kind,
        plan.Description.Replace(directory, "<demo>", StringComparison.Ordinal),
        Array.AsReadOnly(plan.Inputs.Select(input => DemoPlan(input, directory)).ToArray()));

    static object[] Columns(IReadOnlyList<CurioColumn> columns) => columns.Select(column => (object)new
    { name = column.Name, type = column.Type.ToString().ToLowerInvariant(), nullable = column.IsNullable }).ToArray();
}
