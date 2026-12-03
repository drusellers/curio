namespace ACM.Curio;

public sealed partial class CurioQuery
{
    sealed class FilterOperator(IOperator source, CurioBoundPredicate predicate) : IOperator
    {
        public IReadOnlyList<CurioResultColumn> Columns => source.Columns;
        public CurioQueryPlan Plan { get; } = CurioQuery.Plan("Filter", predicate.Description, source.Plan);
        public IEnumerable<CurioQueryRow> Execute()
        {
            foreach (var row in source.Execute())
                if (predicate.Evaluate(row) == CurioTruth.True) yield return row;
        }
    }
}
