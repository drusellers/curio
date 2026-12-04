using System.Globalization;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Cli;

internal static class SqlUpdateCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args, Func<string[], byte[]> encode)
    {
        const string usage = "Use <directory> sql update \"<UPDATE>\" [--param name typed-value]... [--all] [--explain] [--buffer-rows n] [--buffer-bytes n]. Non-transactional writes.";
        if (args.Length < 4 || args[2] != "update") throw new UsageException(usage);
        var parameters = new List<KeyValuePair<string, CurioValue>>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new HashSet<string>(StringComparer.Ordinal);
        var budget = new CurioQueryBudget(); var explain = false; var all = false; var position = 4;
        string Take()
        {
            if (position == args.Length) throw new UsageException("Missing UPDATE option argument. " + usage);
            return args[position++];
        }
        while (position < args.Length)
        {
            var option = Take();
            if (option != "--param" && !options.Add(option)) throw new UsageException($"Duplicate UPDATE option: {option}.");
            switch (option)
            {
                case "--explain": explain = true; break;
                case "--all": all = true; break;
                case "--buffer-rows":
                    if (!int.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out var rows) || rows <= 0)
                        throw new UsageException("UPDATE capture row budget must be a positive int32.");
                    budget = budget with { MaxRows = rows }; break;
                case "--buffer-bytes":
                    if (!long.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes <= 0)
                        throw new UsageException("UPDATE capture byte budget must be a positive int64.");
                    budget = budget with { MaxBytes = bytes }; break;
                case "--param":
                    var name = Take(); CurioTableSchema.ValidateName(name);
                    if (!names.Add(name)) throw new UsageException($"Duplicate parameter binding: {name}.");
                    if (parameters.Count == SqlSelectBinder.MaxParameters) throw new UsageException("At most 64 parameter bindings are supported.");
                    parameters.Add(new(name, CurioRecordCodec.Decode(encode([Take()])).Values.Single())); break;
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
        if (statement is not SqlUpdateStatement update) throw new UsageException("sql update requires UPDATE; no other statement is executed.");
        if (update.Where is null && !explain && !all) throw new UsageException("UPDATE without WHERE targets every row; add --all deliberately, or inspect with --explain.");
        if (update.Where is not null && all) throw new UsageException("--all is only for UPDATE without WHERE; do not combine it with a predicate.");
        var snapshot = parameters.ToArray();
        return (connection, output) =>
        {
            var command = SqlUpdateBinder.Bind(connection, statement, snapshot, budget);
            var plan = command.Explain();
            if (explain) { CliApplication.Json(output, new { plan }); return; }
            var result = command.Execute();
            CliApplication.Json(output, new { command = "UPDATE", result.AffectedRows, result.RecordIds, plan, cache = connection.BufferPool.Stats });
        };
    }

    internal static void ReportFailure(TextWriter error, SqlUpdateException exception) => CliApplication.Json(error, new
    {
        error = new { kind = "updateFailure", exception.Message, exception.CompletedRows, exception.CompletedRecordIds,
            exception.Phase, exception.FailedRecordId, exception.AttemptedRowMayHaveChanged, exception.Span,
            cause = exception.InnerException?.Message, rollbackPerformed = false },
    });
}
