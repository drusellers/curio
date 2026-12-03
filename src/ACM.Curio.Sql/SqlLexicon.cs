using System.Collections.Immutable;
using ACM.Curio.Parsing;

namespace ACM.Curio.Sql;

internal sealed record SqlToken(string Text, PegSpan Span);
internal sealed class SqlLexicon
{
    static readonly string[] Reserved = ("SELECT FROM AS INNER LEFT OUTER JOIN ON WHERE AND OR NOT IS NULL ORDER BY ASC DESC NULLS FIRST LAST LIMIT " +
        "TRUE FALSE DISTINCT GROUP HAVING UNION ALL OFFSET RIGHT FULL CROSS IN LIKE BETWEEN EXISTS CASE WHEN THEN ELSE END " +
        "CREATE TABLE DROP IF INSERT INTO VALUES UPDATE SET DELETE RETURNING PRIMARY KEY UNIQUE DEFAULT REFERENCES CHECK " +
        "BIGINT INT64 INTEGER TEXT DATETIME DATETIMEZ DURATION CHAR VARCHAR").Split(' ');
    readonly Dictionary<string, PegParser<string>> _words;
    internal PegParser<string> Trivia { get; }
    internal PegParser<SqlIdentifier> RawIdentifier { get; }
    internal PegParser<SqlIdentifier> Identifier { get; }
    internal PegParser<SqlColumnExpression> Column { get; }
    internal PegParser<SqlExpression> Scalar { get; }
    internal PegParser<SqlExpression> UnsignedCount { get; }

    internal SqlLexicon()
    {
        var continuation = Peg.Character(c => char.IsAsciiLetterOrDigit(c) || c == '_', "identifier continuation");
        _words = Reserved.ToDictionary(word => word, word => Peg.Literal(word, true).Before(continuation.Not("keyword boundary")));
        var whitespace = Peg.Character(char.IsWhiteSpace, "whitespace");
        var line = Peg.Literal("--").After(Peg.Character(c => c is not ('\r' or '\n' or '\0'), "comment character").Many().Capture());
        var blockBody = Peg.Choice(Peg.Literal("/*"), Peg.Literal("*/")).Not("non-nested comment body")
            .After(Peg.Character(c => c != '\0', "comment character")).Many().Capture();
        var block = Peg.Literal("/*").After(blockBody).Before(Peg.Literal("*/").Label("closing */"));
        var triviaStart = Peg.Choice(whitespace.Select(_ => true), Peg.Literal("--").Select(_ => true), Peg.Literal("/*").Select(_ => true));
        Trivia = Peg.Choice(whitespace.Many(1).Capture(), line, block).ManyWhile(triviaStart).Select(_ => "");
        var name = Peg.Character(c => char.IsAsciiLetter(c) || c == '_', "identifier")
            .Then(continuation.Many(max: 63)).Capture().Before(continuation.Not("identifier of at most 64 characters"));
        RawIdentifier = Peg.Choice(_words.Values.ToArray()).Not("non-reserved identifier").After(name).Spanned()
            .Select(value => new SqlIdentifier(value.Value, value.Span));
        Identifier = RawIdentifier.Before(Trivia);
        var secondPart = OptionalWhen(Peg.Literal("."), Symbol(".").After(Identifier));
        Column = Identifier.Then(secondPart).Select(pair => new SqlColumnExpression(
            pair.Right.HasValue ? ImmutableArray.Create(pair.Left, pair.Right.Value) : ImmutableArray.Create(pair.Left),
            Cover(pair.Left.Span, pair.Right.HasValue ? pair.Right.Value.Span : pair.Left.Span)));
        var integerBody = Peg.Choice(Peg.Literal("+"), Peg.Literal("-")).Optional()
            .Then(Peg.Character(char.IsAsciiDigit, "decimal digit").Many(1, 128)).Capture()
            .Before(continuation.Not("integer boundary (maximum 128 digits)"));
        var integer = integerBody.Spanned().Select(value => (SqlExpression)new SqlIntegerExpression(value.Value, value.Span)).Before(Trivia);
        var unsigned = Peg.Character(char.IsAsciiDigit, "unsigned decimal digit").Many(1, 128).Capture()
            .Before(continuation.Not("integer boundary (maximum 128 digits)")).Spanned()
            .Select(value => (SqlExpression)new SqlIntegerExpression(value.Value, value.Span)).Before(Trivia);
        var plain = Peg.Character(c => c != '\'' && c != '\0' && !char.IsSurrogate(c), "string character").Select(c => c.ToString());
        var pair = Peg.Character(char.IsHighSurrogate, "high surrogate").Then(Peg.Character(char.IsLowSurrogate, "low surrogate")).Capture();
        var content = Peg.Choice(Peg.Literal("''").Select(_ => "'"), plain, pair).Many().Select(values => string.Concat(values));
        var text = Peg.Literal("'").After(content).Before(Peg.Literal("'").Label("closing string quote")).Spanned()
            .Select(value => (SqlExpression)new SqlStringExpression(value.Value, value.Span)).Before(Trivia);
        var rawParameter = Peg.Literal("@").After(name.Spanned()).Select(value => (SqlExpression)new SqlParameterExpression(
            new SqlIdentifier(value.Value, value.Span), new PegSpan(value.Span.Start - 1, value.Span.Length + 1))).Before(Trivia);
        var nullValue = Keyword("NULL").Select(token => (SqlExpression)new SqlNullExpression(token.Span));
        Scalar = Peg.Choice(text, integer, rawParameter, nullValue, Column.Select(value => (SqlExpression)value));
        UnsignedCount = Peg.Choice(unsigned, rawParameter);
    }
    internal PegParser<string> Word(string text) => _words[text];
    internal PegParser<SqlToken> Keyword(string text) => Token(Word(text));
    internal PegParser<SqlToken> Symbol(string text) => Token(Peg.Literal(text));
    PegParser<SqlToken> Token(PegParser<string> raw) => raw.Spanned().Select(value => new SqlToken(value.Value, value.Span)).Before(Trivia);
    internal static PegSpan Cover(PegSpan first, PegSpan last) => new(first.Start, last.End - first.Start);
    // Once an introducer is present its body is required, even if that body is malformed.
    internal static PegParser<PegOption<T>> OptionalWhen<T, U>(PegParser<U> start, PegParser<T> body) => Peg.Choice(
        start.Peek().After(body).Select(value => new PegOption<T>(value)),
        start.Not().Select(_ => default(PegOption<T>)));
}
