using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Cli;

internal static class SqlInsertCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args, Func<string[], byte[]> encode)
    {
        const string usage = "Use <directory> sql insert \"<INSERT VALUES>\" [--param name typed-value]... [--explain]. Non-transactional writes; sql execute remains SELECT-only.";
        if (args.Length < 4 || args[2] != "insert") throw new UsageException(usage);
        var parameters = new List<KeyValuePair<string, CurioValue>>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explain = false; var position = 4;
        string Take()
        {
            if (position == args.Length) throw new UsageException("Missing INSERT option argument. " + usage);
            return args[position++];
        }
        while (position < args.Length)
        {
            switch (Take())
            {
                case "--explain":
                    if (explain) throw new UsageException("Duplicate --explain option.");
                    explain = true; break;
                case "--param":
                    var name = Take(); CurioTableSchema.ValidateName(name);
                    if (!names.Add(name)) throw new UsageException($"Duplicate parameter binding: {name}.");
                    if (parameters.Count == SqlSelectBinder.MaxParameters) throw new UsageException("At most 64 parameter bindings are supported.");
                    parameters.Add(new(name, CurioRecordCodec.Decode(encode([Take()])).Values.Single()));
                    break;
                default: throw new UsageException(usage);
            }
        }
        SqlStatement statement;
        try
        {
            var parsed = SqlParser.Parse(args[3]);
            if (!parsed.Success) throw new UsageException(parsed.Error!.ToString());
            statement = parsed.Value;
        }
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException) { throw new UsageException(ex.Message); }
        if (statement is not SqlInsertStatement) throw new UsageException("sql insert requires INSERT VALUES; no other statement is executed.");
        var snapshot = parameters.ToArray();
        return (connection, output) =>
        {
            var command = SqlInsertBinder.Bind(connection, statement, snapshot);
            var bound = command.Explain();
            var plan = new { bound.Kind, bound.Table, bound.TableId, bound.RowCount, bound.Transactional, bound.FailurePolicy,
                columns = bound.Columns.Select(column => new { column.Name, type = column.Type?.ToString().ToLowerInvariant(), nullable = column.IsNullable }).ToArray() };
            if (explain) { CliApplication.Json(output, new { plan }); return; }
            var result = command.Execute();
            CliApplication.Json(output, new { command = "INSERT", result.AffectedRows, result.RecordIds, plan, cache = connection.BufferPool.Stats });
        };
    }

    internal static void ReportFailure(TextWriter error, SqlInsertException exception) => CliApplication.Json(error, new
    {
        error = new { kind = "insertFailure", exception.Message, exception.CompletedRows, exception.CompletedRecordIds,
            exception.FailedRowIndex, exception.AttemptedRowMayHaveChanged, exception.Span,
            cause = exception.InnerException?.Message, rollbackPerformed = false },
    });
}
