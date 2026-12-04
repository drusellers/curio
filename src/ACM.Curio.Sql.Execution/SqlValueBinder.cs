using System.Globalization;
using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>Scalar SQL data conversion shared by SELECT literals and INSERT VALUES; no coercion.</summary>
internal static class SqlValueBinder
{
    internal static (CurioValue Value, CurioColumnType? Type) Bind(SqlExpression expression, SqlParameterBindings parameters)
    {
        switch (expression)
        {
            case SqlIntegerExpression integer:
                if (!long.TryParse(integer.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                    throw new SqlBindingException("Integer literal is outside the signed int64 range", integer.Span);
                return (new CurioValue.Int64(value), CurioColumnType.Int64);
            case SqlStringExpression text:
                var literal = new CurioValue.Text(text.Value);
                try { _ = CurioRecordCodec.GetEncodedSize(new CurioRecord(literal)); }
                catch (CurioException ex) { throw new SqlBindingException(ex.Message, text.Span); }
                return (literal, CurioColumnType.Text);
            case SqlNullExpression: return (CurioValue.Null, null);
            case SqlParameterExpression parameter: return parameters.Resolve(parameter);
            default: throw new SqlBindingException("VALUES requires literals or named parameters, not column references or other expressions", expression.Span);
        }
    }
}
