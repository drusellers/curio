namespace ACM.Curio;

public sealed partial class CurioQuery
{
    public CurioQuery OrderBy(params CurioSortKey[] keys) => OrderBy(new CurioQueryBudget(), keys);
    public CurioQuery OrderBy(CurioQueryBudget budget, params CurioSortKey[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return OrderByExpressions(budget, keys.Select(key =>
        {
            ArgumentNullException.ThrowIfNull(key);
            return new CurioSortExpressionKey(new CurioScalarExpression.Column(key.Column), key.Direction, key.Nulls);
        }).ToArray());
    }

    public CurioQuery OrderByExpressions(params CurioSortExpressionKey[] keys) => OrderByExpressions(new CurioQueryBudget(), keys);
    public CurioQuery OrderByExpressions(CurioQueryBudget budget, params CurioSortExpressionKey[] keys)
    {
        ArgumentNullException.ThrowIfNull(budget); ArgumentNullException.ThrowIfNull(keys); budget.Validate();
        if (keys.Length is < 1 or > 64) throw new CurioException("Ordering requires 1..64 sort keys.");
        var bound = keys.Select(key =>
        {
            ArgumentNullException.ThrowIfNull(key);
            if (!Enum.IsDefined(key.Direction) || !Enum.IsDefined(key.Nulls)) throw new CurioException("Invalid sort direction or null placement.");
            return (Scalar: CurioExpressionBinder.Bind(key.Expression, Columns), key.Direction, key.Nulls);
        }).ToArray();
        return new(new SortOperator(_root, _owner, budget, bound), _owner, _depth + 1, _ensureOpen);
    }

    /// <summary>Buffers the right input once, then probes it in input order for every left row.</summary>
    public CurioQuery Join(CurioQuery right, CurioPredicate on, CurioJoinKind kind = CurioJoinKind.Inner,
        string leftAlias = "left", string rightAlias = "right", CurioQueryBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(right); ArgumentNullException.ThrowIfNull(on);
        _ensureOpen(); right._ensureOpen();
        if (_owner.DatabaseIdentity != right._owner.DatabaseIdentity) throw new CurioException("Join inputs must belong to the same database connection.");
        if (!Enum.IsDefined(kind)) throw new CurioException("Invalid join kind.");
        CurioTableSchema.ValidateName(leftAlias); CurioTableSchema.ValidateName(rightAlias);
        if (string.Equals(leftAlias, rightAlias, StringComparison.OrdinalIgnoreCase)) throw new CurioException("Join aliases must be distinct.");
        budget ??= new CurioQueryBudget(); budget.Validate();
        if (Columns.Count + right.Columns.Count > 256) throw new CurioException("Join output exceeds 256 columns.");
        var columns = Array.AsReadOnly(Columns.Select(column => column with { Name = leftAlias + "." + column.Name })
            .Concat(right.Columns.Select(column => column with { Name = rightAlias + "." + column.Name,
                IsNullable = column.IsNullable || kind == CurioJoinKind.Left })).ToArray());
        var predicate = CurioExpressionBinder.Bind(on, columns);
        return new(new JoinOperator(_root, right._root, _owner, columns, predicate, kind, budget), _owner,
            _depth + right._depth + 1, () => { _ensureOpen(); right._ensureOpen(); });
    }
}
