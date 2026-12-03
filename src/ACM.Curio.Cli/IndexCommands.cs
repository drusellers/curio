using ACM.Curio.Types;

namespace ACM.Curio.Cli;

internal static class IndexCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args, Func<string[], byte[]> encode)
    {
        if (args.Length == 3 && args[2] == "list")
            return (connection, output) => CliApplication.Json(output, connection.Indexes.List().Select(index => new
            { index, dirty = connection.Indexes.IsDirty(index.TableId) }));
        if (args.Length < 4) throw new UsageException("Index command/name required.");
        var command = args[2]; var name = args[3]; CurioTableSchema.ValidateName(name);
        if (command == "create" && args.Length == 6)
        {
            CurioTableSchema.ValidateName(args[4]); CurioTableSchema.ValidateName(args[5]);
            return (connection, output) => CliApplication.Json(output,
                connection.Indexes.Create(name, connection.OpenTable(args[4]).Definition.Id, args[5]).Definition);
        }
        if (command == "inspect" && args.Length == 4)
            return (connection, output) => { var index = connection.Indexes.Open(name); CliApplication.Json(output, new { index = index.Definition, tree = index.Info() }); };
        if (command == "rebuild" && args.Length == 4)
            return (connection, output) =>
            {
                var table = connection.OpenTable(name); connection.Indexes.RebuildTable(table.Definition.Id);
                CliApplication.Json(output, new { tableId = table.Definition.Id, rebuilt = true });
            };
        CurioValue? Bound(string token) => token == "*" ? null : CurioRecordCodec.Decode(encode([token])).Values.Single();
        if (command == "find" && args.Length == 5)
        {
            var key = CurioRecordCodec.Decode(encode([args[4]])).Values.Single();
            return (connection, output) =>
            {
                var index = connection.Indexes.Open(name); var rows = index.Find(key);
                CliApplication.Json(output, new { index = name, nodeVisits = index.LastNodeVisits, rows = rows.Select(TableCommands.Row), cache = connection.BufferPool.Stats });
            };
        }
        if (command == "range" && args.Length == 6)
        {
            var lower = Bound(args[4]); var upper = Bound(args[5]);
            return (connection, output) =>
            {
                var index = connection.Indexes.Open(name); var rows = index.Range(lower, upper);
                CliApplication.Json(output, new { index = name, nodeVisits = index.LastNodeVisits, rows = rows.Select(TableCommands.Row), cache = connection.BufferPool.Stats });
            };
        }
        throw new UsageException("Use index list/create/inspect/find/range/rebuild; quote '*' for unbounded range endpoints.");
    }
}
