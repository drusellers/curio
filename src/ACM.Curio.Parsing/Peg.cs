namespace ACM.Curio.Parsing;

/// <summary>Fixed-grammar PEG primitives; all nodes, including failures, are memoized per parse invocation.</summary>
public static class Peg
{
    public static PegParser<string> Literal(string text, bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var expected = "'" + text.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "'";
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return new(expected, (context, position) =>
        {
            var source = context.Input.AsSpan(position);
            if (source.StartsWith(text.AsSpan(), comparison)) return PegMatch<string>.Accept(position + text.Length, context.Input.Substring(position, text.Length));
            var prefix = 0; var available = Math.Min(source.Length, text.Length);
            while (prefix < available)
            {
                var width = ignoreCase && prefix + 1 < available && char.IsSurrogatePair(text, prefix) &&
                    char.IsSurrogatePair(context.Input, position + prefix) ? 2 : 1;
                if (!source.Slice(prefix, width).Equals(text.AsSpan(prefix, width), comparison)) break;
                prefix += width;
            }
            return PegMatch<string>.Reject(PegFailure.At(position + prefix, expected));
        });
    }
    public static PegParser<char> Character(Func<char, bool> predicate, string expected)
    {
        ArgumentNullException.ThrowIfNull(predicate); ArgumentException.ThrowIfNullOrWhiteSpace(expected);
        return new(expected, (context, position) => position < context.Input.Length && predicate(context.Input[position]) ?
            PegMatch<char>.Accept(position + 1, context.Input[position]) : PegMatch<char>.Reject(PegFailure.At(position, expected)));
    }
    public static PegParser<char> AnyCharacter() => Character(_ => true, "any UTF-16 code unit");
    public static PegParser<T> Return<T>(T value) => new("empty", (_, position) => PegMatch<T>.Accept(position, value));
    public static PegParser<T> Fail<T>(string expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expected);
        return new(expected, (_, position) => PegMatch<T>.Reject(PegFailure.At(position, expected)));
    }
    public static PegParser<bool> End() => new("end of input", (context, position) => position == context.Input.Length ?
        PegMatch<bool>.Accept(position, true) : PegMatch<bool>.Reject(PegFailure.At(position, "end of input")));
    public static PegParser<T> Choice<T>(params PegParser<T>[] alternatives)
    {
        ArgumentNullException.ThrowIfNull(alternatives);
        if (alternatives.Length == 0) throw new ArgumentException("Choice requires at least one alternative.", nameof(alternatives));
        var copy = alternatives.ToArray();
        foreach (var alternative in copy) ArgumentNullException.ThrowIfNull(alternative);
        return new("ordered choice", (context, position) =>
        {
            PegFailure? failure = null;
            foreach (var alternative in copy)
            {
                var match = alternative.Read(context, position);
                if (match.Success) return match;
                failure = failure is null ? match.Failure! : failure.Merge(match.Failure!);
            }
            return PegMatch<T>.Reject(failure!);
        });
    }
    public static PegParser<T> Rule<T>(string name, Func<PegParser<T>, PegParser<T>> definition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name); ArgumentNullException.ThrowIfNull(definition);
        PegParser<T>? body = null;
        var rule = new PegParser<T>(name, (context, position) =>
            (body ?? throw new PegGrammarException($"Rule '{name}' was used before its definition completed.")).Read(context, position));
        body = definition(rule) ?? throw new ArgumentException("A rule definition cannot return null.", nameof(definition));
        return rule;
    }
}
