using ACM.Curio.Types;

namespace ACM.Curio;

public sealed partial class CurioQuery
{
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
