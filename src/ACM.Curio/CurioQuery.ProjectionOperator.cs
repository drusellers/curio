namespace ACM.Curio;

public sealed partial class CurioQuery
{
    sealed class ProjectionOperator : IOperator
    {
        readonly IOperator _source;
        readonly CurioBoundScalar[] _expressions;
        public ProjectionOperator(IOperator source, (string Name, CurioBoundScalar Scalar)[] projections)
        {
            _source = source; _expressions = projections.Select(projection => projection.Scalar).ToArray();
            Columns = Array.AsReadOnly(projections.Select(projection => new CurioResultColumn(projection.Name, projection.Scalar.Type, projection.Scalar.Nullable)).ToArray());
            Plan = CurioQuery.Plan("Project", string.Join(", ", projections.Select(projection => $"{projection.Name}={projection.Scalar.Description}")), source.Plan);
        }
        public IReadOnlyList<CurioResultColumn> Columns { get; }
        public CurioQueryPlan Plan { get; }
        public IEnumerable<CurioQueryRow> Execute()
        {
            foreach (var row in _source.Execute())
                yield return new CurioQueryRow(row.SourceIds, new CurioRecord(_expressions.Select(expression => expression.Evaluate(row)).ToArray()));
        }
    }
}
