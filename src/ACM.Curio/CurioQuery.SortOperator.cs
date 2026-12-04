using ACM.Curio.Types;

namespace ACM.Curio;

public sealed partial class CurioQuery
{
    sealed class SortOperator(IOperator source, CurioTable owner, CurioQueryBudget budget,
        (CurioBoundScalar Scalar, CurioSortDirection Direction, CurioNullPlacement Nulls)[] keys) : IOperator
    {
        public IReadOnlyList<CurioResultColumn> Columns => source.Columns;
        public CurioQueryPlan Plan { get; } = CurioQuery.Plan("Sort",
            $"blocking; stable input-order ties; rows<={budget.MaxRows}; bytes<={budget.MaxBytes}; " +
            string.Join(", ", keys.Select(key => $"{key.Scalar.Description} {key.Direction} nulls {key.Nulls}")), source.Plan);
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
                    if (xNull || yNull) order = xNull == yNull ? 0 : xNull == (key.Nulls == CurioNullPlacement.First) ? -1 : 1;
                    else
                    {
                        order = Math.Sign(CurioValueComparer.Instance.Compare(x, y));
                        if (key.Direction == CurioSortDirection.Descending) order = -order;
                    }
                    if (order != 0) return order;
                }
                return a.Ordinal.CompareTo(b.Ordinal);
            });
            foreach (var row in rows) yield return row.Row;
        }
    }
}
