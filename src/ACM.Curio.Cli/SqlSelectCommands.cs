using System.Globalization;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Cli;

internal static class SqlSelectCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args, Func<string[], byte[]> encode)
    {
        const string usage = "Use <directory> sql execute \"<SELECT>\" [--param name typed-value]... [--explain] [--buffer-rows n] [--buffer-bytes n].";
        if (args.Length < 4 || args[2] != "execute") throw new UsageException(usage);
        var parameters = new List<KeyValuePair<string, CurioValue>>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explain = false;
        var budget = new CurioQueryBudget();
        var budgetOptions = new HashSet<string>(StringComparer.Ordinal);
        var position = 4;
        string Take()
        {
            if (position == args.Length) throw new UsageException("Missing SQL option argument. " + usage);
            return args[position++];
        }
        while (position < args.Length)
        {
            switch (Take())
            {
                case "--explain":
                    if (explain) throw new UsageException("Duplicate --explain option.");
                    explain = true;
                    break;
                case "--buffer-rows":
                    if (!budgetOptions.Add("rows")) throw new UsageException("Duplicate --buffer-rows option.");
                    if (!int.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out var rows) || rows <= 0)
                        throw new UsageException("Buffer row budget must be a positive int32.");
                    budget = budget with { MaxRows = rows };
                    break;
                case "--buffer-bytes":
                    if (!budgetOptions.Add("bytes")) throw new UsageException("Duplicate --buffer-bytes option.");
                    if (!long.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes <= 0)
                        throw new UsageException("Buffer byte budget must be a positive int64.");
                    budget = budget with { MaxBytes = bytes };
                    break;
                case "--param":
                    var name = Take();
                    CurioTableSchema.ValidateName(name);
                    if (!names.Add(name)) throw new UsageException($"Duplicate parameter binding: {name}.");
                    if (parameters.Count == SqlSelectBinder.MaxParameters)
                        throw new UsageException($"At most {SqlSelectBinder.MaxParameters} parameter bindings are supported.");
                    var value = CurioRecordCodec.Decode(encode([Take()])).Values.Single();
                    parameters.Add(new(name, value));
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
        catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException)
        { throw new UsageException(ex.Message); }
        if (statement is not SqlSelectStatement select) throw new UsageException("Only SELECT execution is supported.");
        var hasJoins = !select.Joins.IsDefaultOrEmpty;
        if (budgetOptions.Count != 0 && select.OrderBy is null && !hasJoins) throw new UsageException("Buffer budgets require ORDER BY or JOIN.");
        var sortBudget = budgetOptions.Count == 0 || select.OrderBy is null ? null : budget;
        var joinBudget = budgetOptions.Count == 0 || !hasJoins ? null : budget;
        var boundParameters = parameters.ToArray();
        return (connection, output) =>
        {
            var query = SqlSelectBinder.Bind(connection, statement, boundParameters, sortBudget, joinBudget);
            var columns = query.Columns.Select(column => new
            { name = column.Name, type = column.Type?.ToString().ToLowerInvariant(), nullable = column.IsNullable }).ToArray();
            if (explain)
            {
                CliApplication.Json(output, new { plan = query.Explain(), columns });
                return;
            }
            // Finish all reads before emitting JSON, including on late corruption failures.
            var rows = query.Execute().ToArray();
            CliApplication.Json(output, new
            {
                plan = query.Explain(), columns,
                rows = rows.Select(row => new { sourceId = row.SourceId, sourceIds = row.SourceIds, values = CliApplication.FormatValues(row.Record) }),
                cache = connection.BufferPool.Stats,
            });
        };
    }
}
