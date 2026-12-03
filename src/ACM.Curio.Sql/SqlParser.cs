using ACM.Curio.Parsing;

namespace ACM.Curio.Sql;

public sealed class SqlSyntaxLimitException(string name, int limit) : Exception($"SQL {name} limit ({limit}) exceeded.")
{
    public string LimitName { get; } = name;
    public int Limit { get; } = limit;
}

/// <summary>Syntax only. No catalog resolution, scalar conversion, or database access.</summary>
public static class SqlParser
{
    static readonly PegParser<SqlStatement> Grammar = new SqlGrammar().Build();
    public static PegResult<SqlStatement> Parse(string source, PegOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = Grammar.Parse(source, options ?? new PegOptions(MaxMemoEntries: 200_000, MaxEvaluations: 2_000_000, MaxDepth: 256), cancellationToken);
        if (result.Success) ValidateTree(result.Value, cancellationToken);
        return result;
    }
    static void ValidateTree(SqlNode root, CancellationToken cancellation)
    {
        var pending = new Stack<(SqlNode Node, int Depth)>(); pending.Push((root, 1)); var count = 0;
        while (pending.TryPop(out var next))
        {
            cancellation.ThrowIfCancellationRequested();
            if (++count > 4096) throw new SqlSyntaxLimitException("AST node count", 4096);
            if (next.Depth > 64) throw new SqlSyntaxLimitException("AST depth", 64);
            foreach (var child in Children(next.Node)) pending.Push((child, next.Depth + 1));
        }
    }
    static IEnumerable<SqlNode> Children(SqlNode node) => node switch
    {
        SqlSelectStatement s => s.Items.Cast<SqlNode>().Append(s.From).Concat(s.Joins).Concat(Optional(s.Where)).Concat(Optional(s.OrderBy)).Concat(Optional(s.Limit)),
        SqlInsertStatement s => new SqlNode[] { s.Table }.Concat(s.Columns).Concat(s.Rows),
        SqlUpdateStatement s => new SqlNode[] { s.Table }.Concat(s.Assignments).Concat(Optional(s.Where)),
        SqlDeleteStatement s => new SqlNode[] { s.Table }.Concat(Optional(s.Where)),
        SqlCreateTableStatement s => new SqlNode[] { s.Table }.Concat(s.Columns),
        SqlDropTableStatement s => [s.Table],
        SqlSelectItem s => new SqlNode[] { s.Expression }.Concat(Optional(s.Alias)),
        SqlTableReference s => new SqlNode[] { s.Name }.Concat(Optional(s.Alias)),
        SqlJoin s => [s.Table, s.On],
        SqlWhereClause s => [s.Condition],
        SqlOrderClause s => s.Terms,
        SqlOrderTerm s => [s.Column],
        SqlLimitClause s => [s.Count],
        SqlValuesRow s => s.Values,
        SqlAssignment s => [s.Column, s.Value],
        SqlColumnDefinition s => [s.Name],
        SqlColumnExpression s => s.Parts,
        SqlParameterExpression s => [s.Name],
        SqlStarExpression s => Optional(s.Qualifier),
        SqlComparisonPredicate s => [s.Left, s.Right],
        SqlNullPredicate s => [s.Expression],
        SqlLogicalPredicate s => [s.Left, s.Right],
        SqlNotPredicate s => [s.Operand],
        SqlGroupedPredicate s => [s.Predicate],
        _ => [],
    };
    static IEnumerable<SqlNode> Optional(SqlNode? node) => node is null ? [] : [node];
}
