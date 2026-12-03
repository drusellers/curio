namespace ACM.Curio.Parsing;

public readonly record struct PegSpan(int Start, int Length)
{
    public int End => checked(Start + Length);
}
public readonly record struct PegCapture<T>(T Value, PegSpan Span);
public readonly struct PegOption<T>
{
    readonly T _value;
    public PegOption(T value) { _value = value; HasValue = true; }
    public bool HasValue { get; }
    public T Value => HasValue ? _value : throw new InvalidOperationException("The optional parser did not match.");
}

public sealed record PegStatistics(int Evaluations, int RuleEvaluations, int MemoHits, int MemoEntries);

/// <summary>Offsets/columns count UTF-16 code units; line/column are one-based. CRLF is one newline.</summary>
public sealed record PegError(int Offset, int Line, int Column, IReadOnlyList<string> Expected)
{
    public override string ToString() => $"Expected {string.Join(" or ", Expected)} at line {Line}, column {Column} (offset {Offset}).";
}

public sealed class PegResult<T>
{
    readonly T _value;
    internal PegResult(T value, int consumed, PegStatistics statistics)
    { _value = value; Consumed = consumed; Statistics = statistics; Success = true; }
    internal PegResult(PegError error, PegStatistics statistics)
    { _value = default!; Error = error; Statistics = statistics; }
    public bool Success { get; }
    public T Value => Success ? _value : throw new InvalidOperationException("A failed parse has no value.");
    public int Consumed { get; }
    public PegError? Error { get; }
    public PegStatistics Statistics { get; }
}

public enum PegLimitKind { InputLength, MemoEntries, Evaluations, Depth }
public sealed class PegLimitException(PegLimitKind kind, int limit) : Exception($"PEG {kind} limit ({limit}) exceeded.")
{
    public PegLimitKind Kind { get; } = kind;
    public int Limit { get; } = limit;
}
public sealed class PegGrammarException(string message) : Exception(message);

/// <summary>Per-parse work limits, not a CLR heap cap. Recursion has a hard configurable ceiling of 256 nodes.</summary>
public sealed record PegOptions(int MaxInputLength = 65_536, int MaxMemoEntries = 100_000,
    int MaxEvaluations = 1_000_000, int MaxDepth = 128)
{
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxInputLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMemoEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEvaluations);
        if (MaxDepth is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(MaxDepth), "Depth must be 1..256.");
    }
}

internal sealed record PegFailure(int Offset, IReadOnlyList<string> Expected)
{
    internal static PegFailure At(int offset, string expected) => new(offset, Array.AsReadOnly(new[] { expected }));
    internal PegFailure Merge(PegFailure other) => Offset > other.Offset ? this : Offset < other.Offset ? other :
        new(Offset, Array.AsReadOnly(Expected.Concat(other.Expected).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()));
    internal PegError Describe(string input)
    {
        var line = 1; var column = 1;
        for (var index = 0; index < Offset; index++)
        {
            if (input[index] == '\r')
            {
                line++; column = 1;
                if (index + 1 < Offset && input[index + 1] == '\n') index++;
            }
            else if (input[index] == '\n') { line++; column = 1; }
            else column++;
        }
        return new(Offset, line, column, Expected);
    }
}

internal readonly record struct PegMatch<T>(bool Success, int Next, T Value, PegFailure? Failure)
{
    internal static PegMatch<T> Accept(int next, T value) => new(true, next, value, null);
    internal static PegMatch<T> Reject(PegFailure failure) => new(false, 0, default!, failure);
}
