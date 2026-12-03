using ACM.Curio.Types;
using ACM.Curio.Indexes;

namespace ACM.Curio;

public sealed partial class CurioQuery
{
    sealed class ScanOperator : IOperator
    {
        readonly CurioTable _table;
        readonly CurioIndex? _index;
        readonly CurioValue? _lower, _upper;
        public ScanOperator(CurioTable table, CurioIndex? index, CurioValue? lower, CurioValue? upper)
        {
            _table = table; _index = index; _lower = lower; _upper = upper;
            Columns = Array.AsReadOnly(table.Schema.Columns.Select(column => new CurioResultColumn(column.Name, column.Type, column.IsNullable)).ToArray());
            var identity = $"table={table.Schema.Name}; tableId={table.Definition.Id}; database={table.DatabaseIdentity}";
            Plan = CurioQuery.Plan(index is null ? "TableScan" : "IndexScan", index is null ? identity :
                $"{identity}; index={index.Definition.Name}; lower={CurioExpressionBinder.Describe(lower)}; upper={CurioExpressionBinder.Describe(upper)}; null keys omitted");
        }
        public IReadOnlyList<CurioResultColumn> Columns { get; }
        public CurioQueryPlan Plan { get; }
        public IEnumerable<CurioQueryRow> Execute()
        {
            var rows = _index is null ? _table.EnumerateRows() : _index.EnumerateRange(_lower, _upper);
            foreach (var row in rows) yield return new CurioQueryRow(row.Id, row.Record);
        }
    }
}
