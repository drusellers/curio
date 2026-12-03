using System.Globalization;

using ACM.Curio.Types;

namespace ACM.Curio.Cli;

internal static class QueryCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args, Func<string[], byte[]> encode)
    {
        if (args.Length < 3) throw new UsageException("Use query <table> [--join ...] [--where column op value] [--select columns] [--order-by keys] [--limit n] [--explain].");
        var tableName = args[2]; CurioTableSchema.ValidateName(tableName);
        var predicates = new List<CurioPredicate>();
        var projections = new List<CurioProjection>();
        var order = new List<CurioSortKey>();
        (CurioJoinKind Kind, string Table, string Left, string Right)? join = null;
        int bufferRows = 10_000; long bufferBytes = 16 * 1024 * 1024;
        var singleton = new HashSet<string>(StringComparer.Ordinal);
        string? indexName = null;
        CurioValue? lower = null, upper = null;
        int? limit = null;
        var explain = false;
        var position = 3;
        string Take()
        {
            if (position == args.Length) throw new UsageException("Missing query option argument.");
            return args[position++];
        }
        string Name() { var name = Take(); CurioTableSchema.ValidateName(name); return name; }
        static void ValidateReference(string name) { foreach (var part in name.Split('.')) CurioTableSchema.ValidateName(part); }
        string Reference() { var name = Take(); ValidateReference(name); return name; }
        CurioValue Value(string token) => CurioRecordCodec.Decode(encode([token])).Values.Single();
        CurioValue? Bound() { var token = Take(); return token == "*" ? null : Value(token); }
        while (position < args.Length)
        {
            var option = Take();
            if (option is "--index" or "--lower" or "--upper" or "--limit" or "--explain" or "--join" or "--buffer-rows" or "--buffer-bytes")
                if (!singleton.Add(option)) throw new UsageException($"Duplicate query option: {option}.");
            switch (option)
            {
                case "--join":
                    var kind = Take() switch { "inner" => CurioJoinKind.Inner, "left" => CurioJoinKind.Left,
                        _ => throw new UsageException("Join kind must be inner or left.") };
                    join = (kind, Name(), Name(), Name()); break;
                case "--order-by":
                    foreach (var token in Take().Split(','))
                    {
                        var parts = token.Split(':');
                        if (parts.Length is < 1 or > 3) throw new UsageException("Order-by uses column[:asc|desc[:first|last]].");
                        ValidateReference(parts[0]);
                        var direction = parts.Length < 2 ? CurioSortDirection.Ascending : parts[1] switch
                        { "asc" => CurioSortDirection.Ascending, "desc" => CurioSortDirection.Descending, _ => throw new UsageException("Sort direction must be asc or desc.") };
                        var nulls = parts.Length < 3 ? CurioNullPlacement.Last : parts[2] switch
                        { "first" => CurioNullPlacement.First, "last" => CurioNullPlacement.Last, _ => throw new UsageException("Null placement must be first or last.") };
                        order.Add(new CurioSortKey(parts[0], direction, nulls));
                    }
                    break;
                case "--buffer-rows":
                    if (!int.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out bufferRows) || bufferRows <= 0)
                        throw new UsageException("Buffer row budget must be a positive int32.");
                    break;
                case "--buffer-bytes":
                    if (!long.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out bufferBytes) || bufferBytes <= 0)
                        throw new UsageException("Buffer byte budget must be a positive int64.");
                    break;
                case "--index": indexName = Name(); break;
                case "--lower": lower = Bound(); break;
                case "--upper": upper = Bound(); break;
                case "--limit":
                    if (!int.TryParse(Take(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                        throw new UsageException("Query limit must be a non-negative 32-bit decimal integer.");
                    limit = count; break;
                case "--explain": explain = true; break;
                case "--where":
                    var column = new CurioScalarExpression.Column(Reference());
                    var operation = Take();
                    if (operation is "is-null" or "is-not-null")
                        predicates.Add(new CurioPredicate.IsNull(column, operation == "is-not-null"));
                    else
                    {
                        var comparison = operation switch
                        {
                            "eq" => CurioComparison.Equal, "ne" => CurioComparison.NotEqual,
                            "lt" => CurioComparison.Less, "le" => CurioComparison.LessOrEqual,
                            "gt" => CurioComparison.Greater, "ge" => CurioComparison.GreaterOrEqual,
                            _ => throw new UsageException("Where operators: eq/ne/lt/le/gt/ge/is-null/is-not-null."),
                        };
                        predicates.Add(new CurioPredicate.Compare(column, comparison, new CurioScalarExpression.Literal(Value(Take()))));
                    }
                    break;
                case "--select":
                    foreach (var token in Take().Split(','))
                    {
                        var names = token.Split(':');
                        if (names.Length is < 1 or > 2) throw new UsageException("Select uses source[:alias] entries separated by commas.");
                        foreach (var name in names) ValidateReference(name);
                        projections.Add(new CurioProjection(names[^1], new CurioScalarExpression.Column(names[0])));
                    }
                    break;
                case "--literal":
                    var alias = Reference();
                    projections.Add(new CurioProjection(alias, new CurioScalarExpression.Literal(Value(Take()))));
                    break;
                default: throw new UsageException($"Unknown query option: {option}.");
            }
        }
        if (indexName is null && (singleton.Contains("--lower") || singleton.Contains("--upper")))
            throw new UsageException("Index bounds require --index.");
        if (projections.Count > 64) throw new UsageException("At most 64 projected columns are supported.");
        if (order.Count > 64) throw new UsageException("At most 64 sort keys are supported.");
        if (join is null && order.Count == 0 && (singleton.Contains("--buffer-rows") || singleton.Contains("--buffer-bytes")))
            throw new UsageException("Buffer budgets require a join or order-by.");
        var budget = new CurioQueryBudget(bufferRows, bufferBytes);
        var sortKeys = order.ToArray();
        var filters = predicates.ToArray(); var selected = projections.ToArray();
        return (connection, output) =>
        {
            var table = connection.OpenTable(tableName);
            var query = indexName is null ? CurioQuery.TableScan(table) :
                CurioQuery.IndexScan(table, connection.Indexes.Open(indexName), lower, upper);
            if (join is { } spec)
                query = query.Join(CurioQuery.TableScan(connection.OpenTable(spec.Table)),
                    new CurioPredicate.Compare(new CurioScalarExpression.Column("left." + spec.Left), CurioComparison.Equal,
                        new CurioScalarExpression.Column("right." + spec.Right)), spec.Kind, budget: budget);
            foreach (var predicate in filters) query = query.Where(predicate);
            if (selected.Length > 0) query = query.Select(selected);
            if (sortKeys.Length > 0) query = query.OrderBy(budget, sortKeys);
            if (limit.HasValue) query = query.Limit(limit.Value);
            var columns = query.Columns.Select(column => new
            { name = column.Name, type = column.Type?.ToString().ToLowerInvariant(), nullable = column.IsNullable }).ToArray();
            if (explain)
            {
                CliApplication.Json(output, new { plan = query.Explain(), columns });
                return;
            }
            // Materialize before printing so a later read error never emits partial JSON.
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
