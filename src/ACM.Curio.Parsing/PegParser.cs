namespace ACM.Curio.Parsing;

/// <summary>Immutable typed PEG node. Character predicates and semantic actions must be pure.</summary>
public sealed class PegParser<T>
{
    readonly Func<PegContext, int, PegMatch<T>> _body;
    internal PegParser(string name, Func<PegContext, int, PegMatch<T>> body) { Name = name; _body = body; }
    public string Name { get; }
    internal PegMatch<T> Read(PegContext context, int position) => context.Evaluate(this, position, _body);

    /// <summary>Full-input parse. PEG choices commit locally; trailing text does not reopen a successful choice.</summary>
    public PegResult<T> Parse(string input, PegOptions? options = null, CancellationToken cancellationToken = default) =>
        Run(input, options, cancellationToken, true);
    public PegResult<T> ParsePrefix(string input, PegOptions? options = null, CancellationToken cancellationToken = default) =>
        Run(input, options, cancellationToken, false);
    PegResult<T> Run(string input, PegOptions? options, CancellationToken cancellation, bool complete)
    {
        ArgumentNullException.ThrowIfNull(input); options ??= new PegOptions(); options.Validate();
        cancellation.ThrowIfCancellationRequested();
        if (input.Length > options.MaxInputLength) throw new PegLimitException(PegLimitKind.InputLength, options.MaxInputLength);
        var context = new PegContext(input, options, cancellation);
        var match = Read(context, 0);
        if (match.Success && (!complete || match.Next == input.Length)) return new(match.Value, match.Next, context.Statistics);
        var failure = match.Success ? PegFailure.At(match.Next, "end of input") : match.Failure!;
        return new(failure.Describe(input), context.Statistics);
    }

    public PegParser<U> Select<U>(Func<T, U> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new("map", (context, position) =>
        {
            var match = Read(context, position);
            return match.Success ? PegMatch<U>.Accept(match.Next, map(match.Value)) : PegMatch<U>.Reject(match.Failure!);
        });
    }
    public PegParser<(T Left, U Right)> Then<U>(PegParser<U> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return new("sequence", (context, position) =>
        {
            var left = Read(context, position);
            if (!left.Success) return PegMatch<(T, U)>.Reject(left.Failure!);
            var right = next.Read(context, left.Next);
            return right.Success ? PegMatch<(T, U)>.Accept(right.Next, (left.Value, right.Value)) : PegMatch<(T, U)>.Reject(right.Failure!);
        });
    }
    public PegParser<T> Before<U>(PegParser<U> next) => Then(next).Select<T>(pair => pair.Left);
    public PegParser<U> After<U>(PegParser<U> next) => Then(next).Select<U>(pair => pair.Right);
    public PegParser<PegOption<T>> Optional() => new("optional", (context, position) =>
    {
        var match = Read(context, position);
        return match.Success ? PegMatch<PegOption<T>>.Accept(match.Next, new PegOption<T>(match.Value)) :
            PegMatch<PegOption<T>>.Accept(position, default);
    });
    public PegParser<IReadOnlyList<T>> Many(int min = 0, int? max = null)
    {
        if (min < 0 || max < 0 || max < min) throw new ArgumentOutOfRangeException(nameof(min), "Require 0 <= min <= max.");
        return new("repetition", (context, position) =>
        {
            var values = new List<T>(); var next = position;
            while (!max.HasValue || values.Count < max.Value)
            {
                var match = Read(context, next);
                if (!match.Success)
                {
                    if (values.Count < min) return PegMatch<IReadOnlyList<T>>.Reject(match.Failure!);
                    break;
                }
                if (match.Next <= next) throw new PegGrammarException($"Repeated rule '{Name}' succeeded without consuming input at offset {next}.");
                values.Add(match.Value); next = match.Next;
            }
            return PegMatch<IReadOnlyList<T>>.Accept(next, values.AsReadOnly());
        });
    }
    /// <summary>Predictive repetition: once start matches, a failed item is an error, not termination.</summary>
    public PegParser<IReadOnlyList<T>> ManyWhile<U>(PegParser<U> start, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(start); ArgumentOutOfRangeException.ThrowIfNegative(max);
        return new("predictive repetition", (context, position) =>
        {
            var values = new List<T>(); var next = position;
            while (values.Count < max && start.Read(context, next).Success)
            {
                var match = Read(context, next);
                if (!match.Success) return PegMatch<IReadOnlyList<T>>.Reject(match.Failure!);
                if (match.Next <= next) throw new PegGrammarException("Predictive repetition must consume input.");
                values.Add(match.Value); next = match.Next;
            }
            return PegMatch<IReadOnlyList<T>>.Accept(next, values.AsReadOnly());
        });
    }
    /// <summary>Separated list: after a successful separator, the next item is required.</summary>
    public PegParser<IReadOnlyList<T>> SeparatedBy<U>(PegParser<U> separator, int min = 0, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(separator);
        if (min < 0 || max < min) throw new ArgumentOutOfRangeException(nameof(min));
        return new("separated list", (context, position) =>
        {
            var values = new List<T>(); var next = position;
            if (max == 0) return PegMatch<IReadOnlyList<T>>.Accept(next, values.AsReadOnly());
            var first = Read(context, next);
            if (!first.Success) return min == 0 ? PegMatch<IReadOnlyList<T>>.Accept(next, values.AsReadOnly()) : PegMatch<IReadOnlyList<T>>.Reject(first.Failure!);
            if (first.Next <= next) throw new PegGrammarException("List items must consume input.");
            values.Add(first.Value); next = first.Next;
            while (values.Count < max)
            {
                var split = separator.Read(context, next);
                if (!split.Success) break;
                if (split.Next <= next) throw new PegGrammarException("List separators must consume input.");
                var item = Read(context, split.Next);
                if (!item.Success) return PegMatch<IReadOnlyList<T>>.Reject(item.Failure!);
                if (item.Next <= split.Next) throw new PegGrammarException("List items must consume input.");
                values.Add(item.Value); next = item.Next;
            }
            return values.Count < min ? PegMatch<IReadOnlyList<T>>.Reject(PegFailure.At(next, "list item")) :
                PegMatch<IReadOnlyList<T>>.Accept(next, values.AsReadOnly());
        });
    }
    public PegParser<T> Peek() => new("positive lookahead", (context, position) =>
    {
        var match = Read(context, position);
        return match.Success ? PegMatch<T>.Accept(position, match.Value) : match;
    });
    public PegParser<bool> Not(string expected = "negative lookahead")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expected);
        return new("negative lookahead", (context, position) => Read(context, position).Success ?
            PegMatch<bool>.Reject(PegFailure.At(position, expected)) : PegMatch<bool>.Accept(position, true));
    }
    public PegParser<T> Label(string expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expected);
        return new(expected, (context, position) =>
        {
            var match = Read(context, position);
            return !match.Success && match.Failure!.Offset == position ? PegMatch<T>.Reject(PegFailure.At(position, expected)) : match;
        });
    }
    public PegParser<string> Capture() => new("capture", (context, position) =>
    {
        var match = Read(context, position);
        return match.Success ? PegMatch<string>.Accept(match.Next, context.Input[position..match.Next]) : PegMatch<string>.Reject(match.Failure!);
    });
    public PegParser<PegCapture<T>> Spanned() => new("span", (context, position) =>
    {
        var match = Read(context, position);
        return match.Success ? PegMatch<PegCapture<T>>.Accept(match.Next, new(match.Value, new(position, match.Next - position))) :
            PegMatch<PegCapture<T>>.Reject(match.Failure!);
    });
}
