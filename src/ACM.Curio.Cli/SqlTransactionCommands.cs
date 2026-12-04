using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;

namespace ACM.Curio.Cli;

internal static class SqlTransactionCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args)
    {
        const string usage = "Use <directory> sql transaction \"<write statement>\"... [--all]. At most 64 statements; no parameters/SELECT.";
        if (args.Length < 4) throw new UsageException(usage);
        var all = args[^1] == "--all"; var sources = args[3..(all ? args.Length - 1 : args.Length)];
        if (sources.Length is < 1 or > 64) throw new UsageException(usage);
        var statements = new List<SqlStatement>(); var unfiltered = false;
        foreach (var source in sources)
        {
            try
            {
                var parsed = SqlParser.Parse(source); if (!parsed.Success) throw new UsageException(parsed.Error!.ToString());
                if (parsed.Value is not (SqlInsertStatement or SqlUpdateStatement or SqlDeleteStatement or SqlCreateTableStatement or SqlDropTableStatement))
                    throw new UsageException(usage);
                unfiltered |= parsed.Value is SqlUpdateStatement { Where: null } or SqlDeleteStatement { Where: null };
                statements.Add(parsed.Value);
            }
            catch (Exception ex) when (ex is PegLimitException or SqlSyntaxLimitException) { throw new UsageException(ex.Message); }
        }
        if (unfiltered && !all) throw new UsageException("Unfiltered UPDATE/DELETE in a transaction requires --all.");
        if (all && !unfiltered) throw new UsageException("--all is only for unfiltered UPDATE/DELETE.");
        return (connection, output) =>
        {
            using var transaction = connection.BeginTransaction();
            var results = new List<object>();
            try
            {
                foreach (var statement in statements)
                {
                    object result = statement switch
                    {
                        SqlInsertStatement => SqlInsertBinder.Bind(transaction.Connection, statement).Execute(),
                        SqlUpdateStatement => SqlUpdateBinder.Bind(transaction.Connection, statement).Execute(),
                        SqlDeleteStatement => SqlDeleteBinder.Bind(transaction.Connection, statement).Execute(),
                        SqlCreateTableStatement => SqlCreateTableBinder.Bind(transaction.Connection, statement).Execute(),
                        SqlDropTableStatement => SqlDropTableBinder.Bind(transaction.Connection, statement).Execute(),
                        _ => throw new InvalidOperationException(),
                    };
                    results.Add(result);
                }
                transaction.Commit(); CliApplication.Json(output, new { committed = true,
                    commitLsn = transaction.CommitLsn, synchronizationProfile = CurioDurability.SynchronizationProfile, powerLossCertified = CurioDurability.PowerLossCertified, results });
            }
            catch (Exception ex) when (ex is SqlBindingException or SqlInsertException or SqlUpdateException or SqlDeleteException or SqlCreateTableException
                or SqlDropTableException or CurioException or CurioTransactionException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                var decision = transaction.CommitDecisionRecorded;
                Exception? cleanup = (ex as CurioTransactionException)?.CleanupFailure;
                if (!decision)
                {
                    try { transaction.Rollback(); }
                    catch (Exception failure) when (failure is CurioTransactionException or IOException or UnauthorizedAccessException or CurioException)
                    { cleanup = failure; }
                }
                throw new SqlTransactionFailure(ex, decision, connection.RecoveryRequired, cleanup);
            }
        };
    }
}
