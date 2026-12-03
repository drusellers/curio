using ACM.Curio.Types;

namespace ACM.Curio;

/// <summary>An immutable, ordered row of scalar values, without names or a schema.</summary>
public sealed class CurioRecord
{
    public CurioRecord(params CurioValue[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var copy = values.ToArray();
        foreach (var value in copy) ArgumentNullException.ThrowIfNull(value);
        Values = Array.AsReadOnly(copy);
    }

    public IReadOnlyList<CurioValue> Values { get; }
}
