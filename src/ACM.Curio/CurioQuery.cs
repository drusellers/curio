using ACM.Curio.Types;
using ACM.Curio.Indexes;

namespace ACM.Curio;

/// <summary>Immutable, bound pull-based operator pipeline. No SQL parsing or automatic planning.</summary>
public sealed partial class CurioQuery
{
    public const int MaxOperators = 24;
    readonly IOperator _root;
    readonly Action _ensureOpen;
    readonly CurioTable _owner;
    readonly int _depth;
    CurioQuery(IOperator root, CurioTable owner, int depth = 1, Action? ensureOpen = null)
    {
        if (depth > MaxOperators) throw new CurioException("Query pipeline exceeds the 24-operator limit.");
        _root = root; _owner = owner; _ensureOpen = ensureOpen ?? owner.EnsureOpen; _depth = depth;
    }
    public IReadOnlyList<CurioResultColumn> Columns => _root.Columns;
    public CurioQueryPlan Explain() => _root.Plan;
    public IEnumerable<CurioQueryRow> Execute()
    {
        _ensureOpen();
        foreach (var row in _root.Execute()) yield return row;
    }

    public static CurioQuery TableScan(CurioTable table)
    {
        ArgumentNullException.ThrowIfNull(table); table.EnsureOpen();
        return new(new ScanOperator(table, null, null, null), table);
    }
    public static CurioQuery IndexScan(CurioTable table, CurioIndex index, CurioValue? lower = null, CurioValue? upper = null)
    {
        ArgumentNullException.ThrowIfNull(table); ArgumentNullException.ThrowIfNull(index); table.EnsureOpen();
        if (table.DatabaseIdentity != index.DatabaseIdentity || table.Definition.Id != index.Definition.TableId)
            throw new CurioException("Index access path belongs to a different table or database.");
        index.ValidateBounds(lower, upper);
        return new(new ScanOperator(table, index, lower, upper), table);
    }
    public CurioQuery Where(CurioPredicate predicate) => new(new FilterOperator(_root, CurioExpressionBinder.Bind(predicate, Columns)), _owner, _depth + 1, _ensureOpen);
    public CurioQuery SelectColumns(params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Select(names.Select(name => new CurioProjection(name, new CurioScalarExpression.Column(name))).ToArray());
    }
    public CurioQuery Select(params CurioProjection[] projections)
    {
        ArgumentNullException.ThrowIfNull(projections);
        if (projections.Length is < 1 or > 64) throw new CurioException("Projection requires 1..64 named expressions.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bound = new List<(string Name, CurioBoundScalar Scalar)>();
        foreach (var projection in projections.ToArray())
        {
            ArgumentNullException.ThrowIfNull(projection); CurioExpressionBinder.ValidateReference(projection.Name);
            if (!names.Add(projection.Name)) throw new CurioException("Duplicate projection alias.");
            bound.Add((projection.Name, CurioExpressionBinder.Bind(projection.Expression, Columns)));
        }
        return new(new ProjectionOperator(_root, bound.ToArray()), _owner, _depth + 1, _ensureOpen);
    }
    public CurioQuery Limit(int count)
    {
        if (count < 0) throw new CurioException("Limit must be non-negative.");
        return new(new LimitOperator(_root, count), _owner, _depth + 1, _ensureOpen);
    }

    static CurioQueryPlan Plan(string kind, string description, params CurioQueryPlan[] children) =>
        new(kind, description, Array.AsReadOnly(children));
}
