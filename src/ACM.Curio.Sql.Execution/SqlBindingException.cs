using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>A binding or non-writing mutation/schema preflight rejection at a half-open UTF-16 source span.</summary>
public sealed class SqlBindingException(string message, PegSpan span)
    : Exception($"{message} (offset {span.Start}, length {span.Length}).")
{
    public PegSpan Span { get; } = span;
}
