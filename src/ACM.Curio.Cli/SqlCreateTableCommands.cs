using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;

namespace ACM.Curio.Cli;

internal static class SqlCreateTableCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args)
    {
        const string usage = "Use <directory> sql create \"<CREATE TABLE>\" [--explain]. Non-transactional DDL.";
        if (args.Length is < 4 or > 5 || args[2] != "create" || (args.Length == 5 && args[4] != "--explain"))
            throw new UsageException(usage);
        SqlStatement statement;
        try
        {
            var parsed = SqlParser.Parse(args[3]);
            if (!parsed.Success) throw new UsageException(parsed.Error!.ToString());
            statement = parsed.Value;
        }
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException) { throw new UsageException(ex.Message); }
        if (statement is not SqlCreateTableStatement) throw new UsageException("sql create requires CREATE TABLE; no other statement is executed.");
        return (connection, output) =>
        {
            var command = SqlCreateTableBinder.Bind(connection, statement);
            var plan = command.Explain();
            if (args.Length == 5) { CliApplication.Json(output, new { plan }); return; }
            var result = command.Execute();
            CliApplication.Json(output, new { command = "CREATE TABLE", result.Created, result.Table, plan, cache = connection.BufferPool.Stats });
        };
    }
    internal static void ReportFailure(TextWriter error, SqlCreateTableException exception) => CliApplication.Json(error, new
    {
        error = new { kind = "createTableFailure", exception.Message, exception.Phase, exception.Table,
            exception.CandidateTableId, exception.DatabaseMayHaveChanged, exception.Span,
            cause = exception.InnerException?.Message, rollbackPerformed = false },
    });
}
