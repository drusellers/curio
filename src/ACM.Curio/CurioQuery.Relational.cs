namespace ACM.Curio;

public enum CurioSortDirection { Ascending, Descending }
public enum CurioNullPlacement { First, Last }
public enum CurioJoinKind { Inner, Left }
public sealed record CurioSortKey(string Column, CurioSortDirection Direction = CurioSortDirection.Ascending,
    CurioNullPlacement Nulls = CurioNullPlacement.Last);

/// <summary>Per blocking buffer: row count and conservatively accounted payload bytes, not a CLR heap cap.</summary>
public sealed record CurioQueryBudget(int MaxRows = 10_000, long MaxBytes = 16 * 1024 * 1024)
{
    internal void Validate()
    {
        if (MaxRows <= 0 || MaxBytes <= 0) throw new CurioException("Query buffer row and byte budgets must be positive.");
    }
    internal long Add(CurioQueryRow row, int count, long bytes)
    {
        if (count >= MaxRows) throw new CurioException("Query buffer row budget exceeded; no external spilling is implemented.");
        long charge = 64 + 24L * row.SourceIds.Count;
        foreach (var value in row.Record.Values)
            charge += 24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) + (value is CurioValue.Text text ? 2L * text.Value.Length : 0);
        if (charge > MaxBytes - bytes) throw new CurioException("Query buffer byte budget exceeded; no external spilling is implemented.");
        return bytes + charge;
    }
}

public sealed partial class CurioQuery
{
    public CurioQuery OrderBy(params CurioSortKey[] keys) => OrderBy(new CurioQueryBudget(), keys);
    public CurioQuery OrderBy(CurioQueryBudget budget, params CurioSortKey[] keys)
    {
        ArgumentNullException.ThrowIfNull(budget); ArgumentNullException.ThrowIfNull(keys); budget.Validate();
        if (keys.Length is < 1 or > 64) throw new CurioException("Ordering requires 1..64 sort keys.");
        var bound = keys.Select(key =>
        {
            ArgumentNullException.ThrowIfNull(key);
            if (!Enum.IsDefined(key.Direction) || !Enum.IsDefined(key.Nulls)) throw new CurioException("Invalid sort direction or null placement.");
            return (Scalar: CurioExpressionBinder.Bind(new CurioScalarExpression.Column(key.Column), Columns), Key: key);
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

    sealed class SortOperator(IOperator source, CurioTable owner, CurioQueryBudget budget,
        (CurioBoundScalar Scalar, CurioSortKey Key)[] keys) : IOperator
    {
        public IReadOnlyList<CurioResultColumn> Columns => source.Columns;
        public CurioQueryPlan Plan { get; } = CurioQuery.Plan("Sort",
            $"blocking; stable input-order ties; rows<={budget.MaxRows}; bytes<={budget.MaxBytes}; " +
            string.Join(", ", keys.Select(key => $"{key.Scalar.Description} {key.Key.Direction} nulls {key.Key.Nulls}")), source.Plan);
        public IEnumerable<CurioQueryRow> Execute()
        {
            // Own a scope after the child reaches EOF, while buffered results are still being yielded.
            using var scope = owner.EnterQueryRead();
            var rows = new List<(CurioQueryRow Row, int Ordinal)>(); long bytes = 0;
            foreach (var row in source.Execute())
            {
                bytes = budget.Add(row, rows.Count, bytes);
                rows.Add((row, rows.Count));
            }
            rows.Sort((a, b) =>
            {
                foreach (var key in keys)
                {
                    var x = key.Scalar.Evaluate(a.Row); var y = key.Scalar.Evaluate(b.Row);
                    var xNull = x is CurioValue.NullValue; var yNull = y is CurioValue.NullValue;
                    int order;
                    if (xNull || yNull) order = xNull == yNull ? 0 : xNull == (key.Key.Nulls == CurioNullPlacement.First) ? -1 : 1;
                    else
                    {
                        order = Math.Sign(CurioValueComparer.Instance.Compare(x, y));
                        if (key.Key.Direction == CurioSortDirection.Descending) order = -order;
                    }
                    if (order != 0) return order;
                }
                return a.Ordinal.CompareTo(b.Ordinal);
            });
            foreach (var row in rows) yield return row.Row;
        }
    }

    sealed class JoinOperator(IOperator left, IOperator right, CurioTable owner, IReadOnlyList<CurioResultColumn> columns,
        CurioBoundPredicate on, CurioJoinKind kind, CurioQueryBudget budget) : IOperator
    {
        public IReadOnlyList<CurioResultColumn> Columns => columns;
        public CurioQueryPlan Plan { get; } = CurioQuery.Plan("NestedLoopJoin",
            $"{kind}; blocking right buffer; rows<={budget.MaxRows}; bytes<={budget.MaxBytes}; on={on.Description}", left.Plan, right.Plan);
        public IEnumerable<CurioQueryRow> Execute()
        {
            using var scope = owner.EnterQueryRead();
            using var cursor = left.Execute().GetEnumerator();
            if (!cursor.MoveNext()) yield break; // Empty left never pulls right.
            var buffered = new List<CurioQueryRow>(); long bytes = 0;
            foreach (var row in right.Execute())
            {
                bytes = budget.Add(row, buffered.Count, bytes);
                buffered.Add(row);
            }
            if (buffered.Count == 0 && kind == CurioJoinKind.Inner) yield break;
            do
            {
                var first = cursor.Current; var matched = false;
                foreach (var second in buffered)
                {
                    var joined = new CurioQueryRow(first.SourceIds.Concat(second.SourceIds).ToArray(),
                        new CurioRecord(first.Record.Values.Concat(second.Record.Values).ToArray()));
                    if (on.Evaluate(joined) != CurioTruth.True) continue;
                    matched = true; yield return joined;
                }
                if (!matched && kind == CurioJoinKind.Left)
                    yield return new CurioQueryRow(first.SourceIds, new CurioRecord(first.Record.Values
                        .Concat(Enumerable.Repeat(CurioValue.Null, right.Columns.Count)).ToArray()));
            } while (cursor.MoveNext());
        }
    }
}
