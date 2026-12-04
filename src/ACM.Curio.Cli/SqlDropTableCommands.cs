using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;

namespace ACM.Curio.Cli;

internal static class SqlDropTableCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args)
    {
        const string usage = "Use <directory> sql drop \"<DROP TABLE>\" [--explain]. Non-transactional DDL.";
        if (args.Length is < 4 or > 5 || args[2] != "drop" || (args.Length == 5 && args[4] != "--explain"))
            throw new UsageException(usage);
        SqlStatement statement;
        try
        {
            var parsed = SqlParser.Parse(args[3]);
            if (!parsed.Success) throw new UsageException(parsed.Error!.ToString());
            statement = parsed.Value;
        }
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException) { throw new UsageException(ex.Message); }
        if (statement is not SqlDropTableStatement) throw new UsageException("sql drop requires DROP TABLE; no other statement is executed.");
        return (connection, output) =>
        {
            var command = SqlDropTableBinder.Bind(connection, statement);
            var plan = command.Explain();
            if (args.Length == 5) { CliApplication.Json(output, new { plan }); return; }
            var result = command.Execute();
            CliApplication.Json(output, new { command = "DROP TABLE", result.Dropped, result.Table, result.DeletedFiles, plan, cache = connection.BufferPool.Stats });
        };
    }
    internal static void ReportFailure(TextWriter error, SqlDropTableException exception) => CliApplication.Json(error, new
    {
        error = new { kind = "dropTableFailure", exception.Message, exception.Phase, exception.Table,
            exception.TableId, exception.DatabaseMayHaveChanged, exception.DeletedFiles, exception.FailedFile, exception.Span,
            cause = exception.InnerException?.Message, rollbackPerformed = false },
    });
}
