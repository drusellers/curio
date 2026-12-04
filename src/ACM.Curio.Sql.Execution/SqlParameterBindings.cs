using ACM.Curio.Parsing;
using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Per-bind immutable-value snapshot; never retains the caller's collection.</summary>
internal sealed class SqlParameterBindings
{
    readonly Dictionary<string, CurioValue> _values = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    internal SqlParameterBindings(IEnumerable<KeyValuePair<string, CurioValue>>? parameters, PegSpan statementSpan)
    {
        if (parameters is null) return;
        foreach (var (name, value) in parameters)
        {
            if (_values.Count == SqlSelectBinder.MaxParameters)
                throw new SqlBindingException($"At most {SqlSelectBinder.MaxParameters} parameter bindings are supported", statementSpan);
            try
            {
                if (name is null) throw new CurioException("Parameter names cannot be null");
                CurioTableSchema.ValidateName(name); // Bare identifier: no leading @, even for reserved words.
                if (value is null) throw new CurioException("Use CurioValue.Null for SQL null, not CLR null");
                _ = CurioRecordCodec.GetEncodedSize(new CurioRecord(value));
            }
            catch (CurioException ex) { throw new SqlBindingException($"Invalid parameter binding '{name}': {ex.Message}", statementSpan); }
            if (!_values.TryAdd(name, value)) throw new SqlBindingException($"Duplicate parameter binding: {name}", statementSpan);
        }
    }

    internal (CurioValue Value, CurioColumnType? Type) Resolve(SqlParameterExpression parameter)
    {
        var name = parameter.Name.Text;
        if (!_values.TryGetValue(name, out var value)) throw new SqlBindingException($"Missing parameter binding: @{name}", parameter.Span);
        _used.Add(name);
        CurioColumnType? type = value switch
        {
            CurioValue.NullValue => null,
            CurioValue.Int64 => CurioColumnType.Int64,
            CurioValue.Text => CurioColumnType.Text,
            CurioValue.DateTimeValue => CurioColumnType.DateTime,
            CurioValue.DateTimeZ => CurioColumnType.DateTimeZ,
            CurioValue.Duration => CurioColumnType.Duration,
            _ => throw new SqlBindingException($"Unsupported parameter value: @{name}", parameter.Span),
        };
        return (value, type);
    }

    internal void EnsureAllUsed(PegSpan statementSpan)
    {
        foreach (var name in _values.Keys)
            if (!_used.Contains(name)) throw new SqlBindingException($"Unused parameter binding: {name}", statementSpan);
    }
}
