using System.Globalization;
using System.Text.Json;

namespace ACM.Curio;

public enum CurioTruth { False, True, Unknown }
public enum CurioComparison { Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual }

public abstract record CurioScalarExpression
{
    private CurioScalarExpression() { }
    public sealed record Column(string Name) : CurioScalarExpression;
    public sealed record Literal(CurioValue Value) : CurioScalarExpression;
}

public abstract record CurioPredicate
{
    private CurioPredicate() { }
    public sealed record Compare(CurioScalarExpression Left, CurioComparison Comparison, CurioScalarExpression Right) : CurioPredicate;
    public sealed record IsNull(CurioScalarExpression Expression, bool Negated = false) : CurioPredicate;
    public sealed record And(CurioPredicate Left, CurioPredicate Right) : CurioPredicate;
    public sealed record Or(CurioPredicate Left, CurioPredicate Right) : CurioPredicate;
    public sealed record Not(CurioPredicate Operand) : CurioPredicate;
    public sealed record Constant(CurioTruth Value) : CurioPredicate;
}

public sealed record CurioProjection(string Name, CurioScalarExpression Expression);
public sealed record CurioResultColumn(string Name, CurioColumnType? Type, bool IsNullable);
public sealed record CurioQueryRow
{
    public CurioQueryRow(CurioRecordId sourceId, CurioRecord record) : this([sourceId], record) { }
    public CurioQueryRow(IReadOnlyList<CurioRecordId> sourceIds, CurioRecord record)
    {
        ArgumentNullException.ThrowIfNull(sourceIds); ArgumentNullException.ThrowIfNull(record);
        if (sourceIds.Count == 0) throw new CurioException("A query row requires source lineage.");
        SourceIds = Array.AsReadOnly(sourceIds.ToArray()); Record = record;
    }
    // Compatibility for single-source callers; joins expose every contributing ID in SourceIds.
    public CurioRecordId SourceId => SourceIds[0];
    public IReadOnlyList<CurioRecordId> SourceIds { get; }
    public CurioRecord Record { get; }
    public void Deconstruct(out CurioRecordId sourceId, out CurioRecord record) { sourceId = SourceId; record = Record; }
}
public sealed record CurioQueryPlan(string Kind, string Description, IReadOnlyList<CurioQueryPlan> Inputs);

internal sealed record CurioBoundScalar(CurioColumnType? Type, bool Nullable, string Description, Func<CurioQueryRow, CurioValue> Evaluate);
internal sealed record CurioBoundPredicate(string Description, Func<CurioQueryRow, CurioTruth> Evaluate);

internal static class CurioExpressionBinder
{
    internal static void ValidateReference(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var part in name.Split('.')) CurioTableSchema.ValidateName(part);
    }

    internal static CurioBoundScalar Bind(CurioScalarExpression expression, IReadOnlyList<CurioResultColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(expression);
        switch (expression)
        {
            case CurioScalarExpression.Column column:
                ValidateReference(column.Name);
                var selected = columns.Select((value, index) => (value, index)).FirstOrDefault(pair =>
                    string.Equals(pair.value.Name, column.Name, StringComparison.OrdinalIgnoreCase));
                if (selected.value is null) throw new CurioException($"Unknown result column: {column.Name}.");
                return new(selected.value.Type, selected.value.IsNullable, $"column({selected.value.Name})", row => row.Record.Values[selected.index]);
            case CurioScalarExpression.Literal literal:
                ArgumentNullException.ThrowIfNull(literal.Value);
                _ = CurioRecordCodec.GetEncodedSize(new CurioRecord(literal.Value));
                CurioColumnType? type = literal.Value switch
                {
                    CurioValue.NullValue => null,
                    CurioValue.Int64 => CurioColumnType.Int64,
                    CurioValue.Text => CurioColumnType.Text,
                    CurioValue.DateTimeValue => CurioColumnType.DateTime,
                    CurioValue.DateTimeZ => CurioColumnType.DateTimeZ,
                    CurioValue.Duration => CurioColumnType.Duration,
                    _ => throw new CurioException("Unsupported literal type."),
                };
                return new(type, type is null, Describe(literal.Value), _ => literal.Value);
            default: throw new CurioException("Unsupported scalar expression.");
        }
    }

    internal static CurioBoundPredicate Bind(CurioPredicate predicate, IReadOnlyList<CurioResultColumn> columns, int depth = 1)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (depth > 32) throw new CurioException("Predicate nesting exceeds the 32-node depth limit.");
        switch (predicate)
        {
            case CurioPredicate.Constant constant:
                if (!Enum.IsDefined(constant.Value)) throw new CurioException("Invalid truth value.");
                return new(constant.Value.ToString(), _ => constant.Value);
            case CurioPredicate.Compare compare:
                if (!Enum.IsDefined(compare.Comparison)) throw new CurioException("Invalid comparison operator.");
                var left = Bind(compare.Left, columns); var right = Bind(compare.Right, columns);
                if (left.Type is not null && right.Type is not null && left.Type != right.Type)
                    throw new CurioException("Comparison operands must have the same scalar type; no implicit coercion.");
                return new($"{compare.Comparison}({left.Description}, {right.Description})", row =>
                {
                    var a = left.Evaluate(row); var b = right.Evaluate(row);
                    if (a is CurioValue.NullValue || b is CurioValue.NullValue) return CurioTruth.Unknown;
                    var order = CurioValueComparer.Instance.Compare(a, b);
                    var matches = compare.Comparison switch
                    {
                        CurioComparison.Equal => order == 0, CurioComparison.NotEqual => order != 0,
                        CurioComparison.Less => order < 0, CurioComparison.LessOrEqual => order <= 0,
                        CurioComparison.Greater => order > 0, CurioComparison.GreaterOrEqual => order >= 0,
                        _ => throw new CurioException("Invalid comparison operator."),
                    };
                    return matches ? CurioTruth.True : CurioTruth.False;
                });
            case CurioPredicate.IsNull isNull:
                var scalar = Bind(isNull.Expression, columns);
                return new($"{(isNull.Negated ? "IsNotNull" : "IsNull")}({scalar.Description})", row =>
                    (scalar.Evaluate(row) is CurioValue.NullValue) != isNull.Negated ? CurioTruth.True : CurioTruth.False);
            case CurioPredicate.Not negation:
                var operand = Bind(negation.Operand, columns, depth + 1);
                return new($"Not({operand.Description})", row => Negate(operand.Evaluate(row)));
            case CurioPredicate.And conjunction:
                var firstPredicate = Bind(conjunction.Left, columns, depth + 1); var secondPredicate = Bind(conjunction.Right, columns, depth + 1); // Bind both, even if runtime can short-circuit.
                return new($"And({firstPredicate.Description}, {secondPredicate.Description})", row =>
                {
                    var first = firstPredicate.Evaluate(row);
                    if (first == CurioTruth.False) return CurioTruth.False;
                    var second = secondPredicate.Evaluate(row);
                    return second == CurioTruth.False ? CurioTruth.False : first == CurioTruth.True && second == CurioTruth.True ? CurioTruth.True : CurioTruth.Unknown;
                });
            case CurioPredicate.Or disjunction:
                var x = Bind(disjunction.Left, columns, depth + 1); var y = Bind(disjunction.Right, columns, depth + 1);
                return new($"Or({x.Description}, {y.Description})", row =>
                {
                    var first = x.Evaluate(row);
                    if (first == CurioTruth.True) return CurioTruth.True;
                    var second = y.Evaluate(row);
                    return second == CurioTruth.True ? CurioTruth.True : first == CurioTruth.False && second == CurioTruth.False ? CurioTruth.False : CurioTruth.Unknown;
                });
            default: throw new CurioException("Unsupported predicate expression.");
        }
    }

    static CurioTruth Negate(CurioTruth value) => value switch
    { CurioTruth.True => CurioTruth.False, CurioTruth.False => CurioTruth.True, _ => CurioTruth.Unknown };

    internal static string Describe(CurioValue? value) => value switch
    {
        null => "unbounded", CurioValue.NullValue => "null",
        CurioValue.Int64 integer => "int64:" + integer.Value.ToString(CultureInfo.InvariantCulture),
        CurioValue.Text text => "text:" + JsonSerializer.Serialize(text.Value),
        CurioValue.DateTimeValue local => "datetime:" + local.Value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        CurioValue.DateTimeZ zoned => "datetimez:" + zoned.Value.ToString("o", CultureInfo.InvariantCulture),
        CurioValue.Duration duration => "duration:" + duration.Value.ToString("c", CultureInfo.InvariantCulture),
        _ => throw new CurioException("Unsupported literal type."),
    };
}
