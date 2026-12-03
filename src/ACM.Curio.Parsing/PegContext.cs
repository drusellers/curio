namespace ACM.Curio.Parsing;

internal sealed class PegContext(string input, PegOptions options, CancellationToken cancellation)
{
    static readonly object InProgress = new();
    readonly Dictionary<(object Rule, int Offset), object> _memo = new();
    int _evaluations, _rules, _hits, _depth;
    internal string Input { get; } = input;
    internal PegStatistics Statistics => new(_evaluations, _rules, _hits, _memo.Count);

    internal PegMatch<T> Evaluate<T>(PegParser<T> parser, int position, Func<PegContext, int, PegMatch<T>> body)
    {
        cancellation.ThrowIfCancellationRequested();
        if (_evaluations >= options.MaxEvaluations) throw new PegLimitException(PegLimitKind.Evaluations, options.MaxEvaluations);
        _evaluations++;
        var key = ((object)parser, position);
        if (_memo.TryGetValue(key, out var cached))
        {
            if (ReferenceEquals(cached, InProgress)) throw new PegGrammarException($"Left recursion at rule '{parser.Name}', offset {position}; use consuming recursion or precedence layers.");
            _hits++;
            return (PegMatch<T>)cached;
        }
        if (_depth >= options.MaxDepth) throw new PegLimitException(PegLimitKind.Depth, options.MaxDepth);
        if (_memo.Count >= options.MaxMemoEntries) throw new PegLimitException(PegLimitKind.MemoEntries, options.MaxMemoEntries);
        _memo.Add(key, InProgress);
        _depth++; _rules++;
        try
        {
            var result = body(this, position);
            _memo[key] = result;
            return result;
        }
        finally { _depth--; }
    }
}
