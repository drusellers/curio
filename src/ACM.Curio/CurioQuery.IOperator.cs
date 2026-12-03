namespace ACM.Curio;

public sealed partial class CurioQuery
{
    interface IOperator
    {
        IReadOnlyList<CurioResultColumn> Columns { get; }
        CurioQueryPlan Plan { get; }
        IEnumerable<CurioQueryRow> Execute();
    }
}
