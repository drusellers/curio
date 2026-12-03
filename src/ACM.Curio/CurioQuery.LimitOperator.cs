using System.Globalization;

namespace ACM.Curio;

public sealed partial class CurioQuery
{
    sealed class LimitOperator(IOperator source, int count) : IOperator
    {
        public IReadOnlyList<CurioResultColumn> Columns => source.Columns;
        public CurioQueryPlan Plan { get; } = CurioQuery.Plan("Limit", count.ToString(System.Globalization.CultureInfo.InvariantCulture), source.Plan);
        public IEnumerable<CurioQueryRow> Execute()
        {
            if (count == 0) yield break; // Do not even acquire the input enumerator/read scope.
            using var cursor = source.Execute().GetEnumerator();
            for (var index = 0; index < count; index++)
            {
                if (!cursor.MoveNext()) yield break;
                yield return cursor.Current;
            }
        }
    }
}
