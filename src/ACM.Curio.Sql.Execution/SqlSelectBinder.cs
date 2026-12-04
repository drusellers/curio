using System.Collections.Immutable;
using System.Globalization;
using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Bind a parsed SELECT to the existing executor. See SQL-SELECT.md.</summary>
public static class SqlSelectBinder
{
    public const int MaxParameters = 64;

    /// <summary>Bind without supplied parameters; parameter references fail as missing bindings.</summary>
    public static CurioQuery Bind(CurioConnection connection, SqlStatement statement) => Bind(connection, statement, null);

    /// <summary>
    /// Reads catalog metadata, never rows or logical writes. The returned plan belongs to this
    /// connection and can be executed repeatedly against its current rows; it is not a snapshot.
    /// Dispose execution enumerators early to release the executor's read scope. Parameters use
    /// bare ordinal-ignore-case names and immutable CurioValue variants; all must be supplied/used.
    /// Their collection is snapshotted during binding, not retained or reread during execution.
    /// </summary>
    public static CurioQuery Bind(CurioConnection connection, SqlStatement statement,
        IEnumerable<KeyValuePair<string, CurioValue>>? parameters) => Bind(connection, statement, parameters, null);

    /// <summary>Bind with an optional sort budget. A supplied budget requires ORDER BY.</summary>
    public static CurioQuery Bind(CurioConnection connection, SqlStatement statement,
        IEnumerable<KeyValuePair<string, CurioValue>>? parameters, CurioQueryBudget? sortBudget) =>
        Bind(connection, statement, parameters, sortBudget, null);

    /// <summary>Per-sort and per-join-right budgets; supplied budgets require the respective operator.</summary>
    public static CurioQuery Bind(CurioConnection connection, SqlStatement statement,
        IEnumerable<KeyValuePair<string, CurioValue>>? parameters, CurioQueryBudget? sortBudget, CurioQueryBudget? joinBudget)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(statement);
        if (statement is not SqlSelectStatement select)
            throw Error("Only SELECT execution is supported", statement);
        var joins = select.Joins.IsDefault ? ImmutableArray<SqlJoin>.Empty : select.Joins;
        if (joins.Length > 8) throw Error("SELECT supports at most 8 joins", select);
        if (sortBudget is not null && select.OrderBy is null) throw Error("A sort budget requires ORDER BY", select);
        if (joinBudget is not null && joins.IsEmpty) throw Error("A join budget requires JOIN", select);
        if (select.Items.IsDefaultOrEmpty || select.Items.Length > 64)
            throw Error("SELECT requires 1..64 projection items", select);

        var bindings = new SqlParameterBindings(parameters, statement.Span);
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { select.From }.Concat(joins.Select(join => join.Table)))
        {
            var name = source.Alias ?? source.Name;
            try { CurioTableSchema.ValidateName(name.Text); }
            catch (CurioException ex) { throw Error(ex.Message, name); }
            if (!aliases.Add(name.Text)) throw Error($"Duplicate table alias: {name.Text}", name);
        }
        var definitions = connection.Catalog.ListTables();
        CurioTable Open(SqlTableReference source)
        {
            var definition = definitions.FirstOrDefault(table => Same(table.Schema.Name, source.Name.Text))
                ?? throw Error($"Unknown table: {source.Name.Text}", source.Name);
            return connection.OpenTable(definition.Schema.Name);
        }
        static IEnumerable<SqlInputColumn> SourceColumns(CurioTable table, SqlTableReference source, string prefix = "") =>
            table.Schema.Columns.Select(column => new SqlInputColumn(column.Name, source.Alias?.Text ?? table.Schema.Name,
                prefix + column.Name, column.Type));
        var table = Open(select.From);
        var query = CurioQuery.TableScan(table);
        var columns = SourceColumns(table, select.From).ToList();
        var work = 0;

        void Check(SqlNode node, int depth)
        {
            if (++work > 4096 || depth > 64) throw Error("SQL binding tree exceeds its node/depth budget", node);
        }
        void Qualify(SqlIdentifier name)
        {
            if (!columns.Any(column => Same(column.Qualifier, name.Text))) throw Error($"Unknown table qualifier: {name.Text}", name);
        }
        SqlInputColumn Column(SqlColumnExpression column)
        {
            if (column.Parts.IsDefaultOrEmpty || column.Parts.Length > 2) throw Error("Expected column or qualifier.column", column);
            if (column.Parts.Length == 2) Qualify(column.Parts[0]);
            var name = column.Parts[^1];
            var matches = columns.Where(candidate => Same(candidate.Name, name.Text) &&
                (column.Parts.Length == 1 || Same(candidate.Qualifier, column.Parts[0].Text))).ToArray();
            if (matches.Length == 0) throw Error($"Unknown column: {name.Text}", name);
            if (matches.Length > 1) throw Error($"Ambiguous column: {name.Text}; qualify it with a table alias", name);
            return matches[0];
        }
        (CurioScalarExpression Expression, CurioColumnType? Type) Scalar(SqlExpression expression)
        {
            Check(expression, 1);
            switch (expression)
            {
                case SqlColumnExpression reference:
                    var column = Column(reference);
                    return (new CurioScalarExpression.Column(column.Path), column.Type);
                case SqlIntegerExpression or SqlStringExpression or SqlNullExpression or SqlParameterExpression:
                    var bound = SqlValueBinder.Bind(expression, bindings);
                    return (new CurioScalarExpression.Literal(bound.Value), bound.Type);
                default: throw Error("Unsupported scalar expression", expression);
            }
        }
        CurioPredicate Predicate(SqlPredicate predicate, int depth = 1)
        {
            Check(predicate, depth);
            switch (predicate)
            {
                case SqlComparisonPredicate compare:
                    var left = Scalar(compare.Left); var right = Scalar(compare.Right);
                    if (left.Type is not null && right.Type is not null && left.Type != right.Type)
                        throw Error("Comparison operands must have the same scalar type; no implicit coercion", compare);
                    var operation = compare.Operator switch
                    {
                        SqlComparison.Equal => CurioComparison.Equal, SqlComparison.NotEqual => CurioComparison.NotEqual,
                        SqlComparison.Less => CurioComparison.Less, SqlComparison.LessOrEqual => CurioComparison.LessOrEqual,
                        SqlComparison.Greater => CurioComparison.Greater, SqlComparison.GreaterOrEqual => CurioComparison.GreaterOrEqual,
                        _ => throw Error("Unsupported comparison operator", compare),
                    };
                    return new CurioPredicate.Compare(left.Expression, operation, right.Expression);
                case SqlNullPredicate test:
                    return new CurioPredicate.IsNull(Scalar(test.Expression).Expression, test.Negated);
                case SqlLogicalPredicate logical:
                    var first = Predicate(logical.Left, depth + 1); var second = Predicate(logical.Right, depth + 1);
                    return logical.Operator switch
                    {
                        SqlLogicalOperator.And => new CurioPredicate.And(first, second),
                        SqlLogicalOperator.Or => new CurioPredicate.Or(first, second),
                        _ => throw Error("Unsupported logical operator", logical),
                    };
                case SqlNotPredicate not: return new CurioPredicate.Not(Predicate(not.Operand, depth + 1));
                case SqlGroupedPredicate group: return Predicate(group.Predicate, depth + 1);
                case SqlTruthPredicate truth: return new CurioPredicate.Constant(truth.Value ? CurioTruth.True : CurioTruth.False);
                default: throw Error("Unsupported predicate", predicate);
            }
        }

        foreach (var join in joins)
        {
            var kind = join.Kind switch
            {
                SqlJoinKind.Inner => CurioJoinKind.Inner,
                SqlJoinKind.Left => CurioJoinKind.Left,
                _ => throw Error("Unsupported join kind", join),
            };
            var rightTable = Open(join.Table);
            var right = CurioQuery.TableScan(rightTable);
            // The executor prefixes each join's inputs. Retain SQL qualifiers separately, and
            // update only physical paths. Earlier ON predicates are already bound to their stage.
            // Only prior sources and this right input are visible while binding this ON clause.
            columns = columns.Select(column => column with { Path = "left." + column.Path })
                .Concat(SourceColumns(rightTable, join.Table, "right.")).ToList();
            var on = Predicate(join.On);
            try { query = query.Join(right, on, kind, budget: joinBudget); }
            catch (CurioException ex) { throw Error(ex.Message, join); }
        }

        if (select.Where is not null)
        {
            var predicate = Predicate(select.Where.Condition);
            try { query = query.Where(predicate); }
            catch (CurioException ex) { throw Error(ex.Message, select.Where.Condition); }
        }
        var projections = new List<CurioProjection>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, CurioScalarExpression expression, SqlNode source)
        {
            if (projections.Count == 64) throw Error("Expanded projection exceeds 64 columns", source);
            if (!names.Add(name)) throw Error($"Duplicate output name: {name}; use distinct aliases", source);
            try { CurioTableSchema.ValidateName(name); }
            catch (CurioException ex) { throw Error(ex.Message, source); }
            projections.Add(new CurioProjection(name, expression));
        }
        foreach (var item in select.Items)
        {
            if (item.Expression is SqlStarExpression star)
            {
                if (item.Alias is not null) throw Error("Wildcard cannot have an output alias", item.Alias);
                if (star.Qualifier is not null) Qualify(star.Qualifier);
                foreach (var column in columns.Where(column => star.Qualifier is null || Same(column.Qualifier, star.Qualifier.Text)))
                    Add(column.Name, new CurioScalarExpression.Column(column.Path), star);
            }
            else
            {
                var scalar = Scalar(item.Expression);
                var name = item.Alias?.Text ?? (item.Expression is SqlColumnExpression reference ? Column(reference).Name : null);
                if (name is null) throw Error("Literal and parameter projections require an explicit output alias", item);
                Add(name, scalar.Expression, (SqlNode?)item.Alias ?? item);
            }
        }
        if (select.OrderBy is { } order)
        {
            if (order.Terms.IsDefaultOrEmpty || order.Terms.Length > 64) throw Error("ORDER BY requires 1..64 keys", order);
            var keys = order.Terms.Select(term =>
            {
                Check(term.Column, 1);
                if (term.Column.Parts.IsDefaultOrEmpty) throw Error("Expected an ORDER BY column reference", term.Column);
                // Only an unqualified output name has alias precedence. Qualified names always
                // resolve against the input, including columns omitted from the final projection.
                var output = term.Column.Parts.Length == 1
                    ? projections.FirstOrDefault(projection => Same(projection.Name, term.Column.Parts[0].Text)) : null;
                var expression = output?.Expression ?? Scalar(term.Column).Expression;
                var direction = term.Direction switch
                {
                    null or SqlOrderDirection.Ascending => CurioSortDirection.Ascending,
                    SqlOrderDirection.Descending => CurioSortDirection.Descending,
                    _ => throw Error("Unsupported sort direction", term),
                };
                var nulls = term.Nulls switch
                {
                    null or SqlNullOrder.Last => CurioNullPlacement.Last,
                    SqlNullOrder.First => CurioNullPlacement.First,
                    _ => throw Error("Unsupported null placement", term),
                };
                return new CurioSortExpressionKey(expression, direction, nulls);
            }).ToArray();
            try { query = query.OrderByExpressions(sortBudget ?? new CurioQueryBudget(), keys); }
            catch (CurioException ex) { throw Error(ex.Message, order); }
        }
        int? limit = null;
        if (select.Limit is { } clause)
        {
            Check(clause.Count, 1);
            switch (clause.Count)
            {
                case SqlIntegerExpression integer:
                    if (!int.TryParse(integer.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                        throw Error("LIMIT must be an unsigned integer in 0..2147483647", integer);
                    limit = count;
                    break;
                case SqlParameterExpression parameter:
                    var bound = bindings.Resolve(parameter);
                    if (bound.Value is not CurioValue.Int64 value || value.Value < 0 || value.Value > int.MaxValue)
                        throw Error("LIMIT parameter must be a non-null int64 in 0..2147483647", parameter);
                    limit = (int)value.Value;
                    break;
                default: throw Error("LIMIT requires an unsigned integer or named int64 parameter", clause.Count);
            }
        }
        bindings.EnsureAllUsed(statement.Span);
        try
        {
            query = query.Select(projections.ToArray());
            return limit.HasValue ? query.Limit(limit.Value) : query;
        }
        catch (CurioException ex) { throw Error(ex.Message, select); }
    }

    static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    static SqlBindingException Error(string message, SqlNode node) => new(message, node.Span);
}
