using System.Globalization;

namespace ACM.Curio.Parsing.Tests;

[TestFixture]
public class GrammarTests
{
    static PegParser<int> Arithmetic()
    {
        var whitespace = Peg.Character(char.IsWhiteSpace, "whitespace").Many();
        PegParser<string> Token(string text) => Peg.Literal(text).Before(whitespace);
        var number = Peg.Character(char.IsAsciiDigit, "digit").Many(1).Capture()
            .Select(text => int.Parse(text, CultureInfo.InvariantCulture)).Before(whitespace);
        var expression = Peg.Rule<int>("expression", self =>
        {
            var atom = Peg.Choice(number, Token("(").After(self).Before(Token(")")));
            var product = atom.Then(Token("*").After(atom).Many()).Select(pair =>
                pair.Right.Aggregate(pair.Left, (a, b) => checked(a * b)));
            return product.Then(Peg.Choice(Token("+"), Token("-")).Then(product).Many()).Select(pair =>
                pair.Right.Aggregate(pair.Left, (a, b) => b.Left == "+" ? checked(a + b.Right) : checked(a - b.Right)));
        });
        return whitespace.After(expression);
    }

    [TestCase("1", 1)]
    [TestCase("1+2*3", 7)]
    [TestCase("(1+2)*3", 9)]
    [TestCase("9-3-2", 4)]
    [TestCase(" 12 + ( 3 * 4 ) - 2 ", 22)]
    [TestCase("((1+2)*3)+4", 13)]
    public void PrecedenceLayersReplaceLeftRecursiveExpressionRules(string source, int expected)
    {
        Assert.That(Arithmetic().Parse(source).Value, Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase("1+")]
    [TestCase("(1+2")]
    [TestCase("1 2")]
    [TestCase("*1")]
    [TestCase("1/**2")]
    public void MalformedExpressionsReturnSyntaxErrors(string source)
    {
        var result = Arithmetic().Parse(source);
        Assert.That(result.Success, Is.False); Assert.That(result.Error!.Expected, Is.Not.Empty);
        Assert.That(result.Error.Offset, Is.InRange(0, source.Length));
    }

    [Test]
    public void LexicalRulesCanHandleDoubledQuotesWithoutADedicatedTokenizer()
    {
        var quote = Peg.Literal("'");
        var content = Peg.Choice(Peg.Literal("''").Select(_ => "'"), Peg.Character(c => c != '\'', "string character").Select(c => c.ToString()));
        var quoted = quote.After(content.Many().Select(values => string.Concat(values))).Before(quote).Spanned();
        Assert.That(quoted.Parse("'Dru''s 👋'").Value, Is.EqualTo(new PegCapture<string>("Dru's 👋", new PegSpan(0, 11))));
        var failure = quoted.Parse("'unterminated");
        Assert.That(failure.Success, Is.False); Assert.That(failure.Error!.Offset, Is.EqualTo(13));
    }

    [Test]
    public void LibraryHasNoDependencyOnTheDatabaseCliOrTestFramework()
    {
        var references = typeof(Peg).Assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();
        Assert.That(references.Any(name => name!.StartsWith("ACM.Curio", StringComparison.Ordinal)), Is.False);
        Assert.That(references.Any(name => name!.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase)), Is.False);
    }

    abstract record Node;
    sealed record Text(string Value) : Node;
    sealed record Sequence(Node Left, Node Right) : Node;
    sealed record Alternative(Node Left, Node Right) : Node;
    sealed record Repeat(Node Child) : Node;
    sealed record Positive(Node Child) : Node;
    sealed record Negative(Node Child) : Node;

    static Node Generate(Random random, int depth)
    {
        if (depth == 0) return new Text(new[] { "", "a", "b", "ab", "ba" }[random.Next(5)]);
        return random.Next(6) switch
        {
            0 => new Sequence(Generate(random, depth - 1), Generate(random, depth - 1)),
            1 => new Alternative(Generate(random, depth - 1), Generate(random, depth - 1)),
            2 => new Repeat(Generate(random, depth - 1)),
            3 => new Positive(Generate(random, depth - 1)),
            4 => new Negative(Generate(random, depth - 1)),
            _ => Generate(random, 0),
        };
    }
    static PegParser<string> Compile(Node node) => node switch
    {
        Text text => Peg.Literal(text.Value),
        Sequence pair => Compile(pair.Left).Then(Compile(pair.Right)).Select(values => values.Left + values.Right),
        Alternative pair => Peg.Choice(Compile(pair.Left), Compile(pair.Right)),
        Repeat repeat => Compile(repeat.Child).Many().Select(values => string.Concat(values)),
        Positive positive => Compile(positive.Child).Peek(),
        Negative negative => Compile(negative.Child).Not().Select(_ => ""),
        _ => throw new InvalidOperationException(),
    };

    // Independent, non-memoized recognizer: nullable int means failure, not a semantic value.
    static int? Recognize(Node node, string source, int position)
    {
        switch (node)
        {
            case Text text: return source.AsSpan(position).StartsWith(text.Value.AsSpan(), StringComparison.Ordinal) ? position + text.Value.Length : null;
            case Sequence pair:
                var first = Recognize(pair.Left, source, position);
                return first.HasValue ? Recognize(pair.Right, source, first.Value) : null;
            case Alternative pair: return Recognize(pair.Left, source, position) ?? Recognize(pair.Right, source, position);
            case Positive positive: return Recognize(positive.Child, source, position).HasValue ? position : null;
            case Negative negative: return Recognize(negative.Child, source, position).HasValue ? null : position;
            case Repeat repeat:
                while (true)
                {
                    var next = Recognize(repeat.Child, source, position);
                    if (!next.HasValue) return position;
                    if (next.Value == position) throw new InvalidOperationException("nullable repeat");
                    position = next.Value;
                }
            default: throw new InvalidOperationException();
        }
    }

    [TestCase(17)]
    [TestCase(104729)]
    [TestCase(8675309)]
    public void SeededGrammarAndInputCorpusMatchesAnIndependentRecognizer(int seed)
    {
        var random = new Random(seed);
        for (var grammar = 0; grammar < 100; grammar++)
        {
            var node = Generate(random, 4); var parser = Compile(node).Capture();
            for (var sample = 0; sample < 20; sample++)
            {
                var source = new string(Enumerable.Range(0, random.Next(13)).Select(_ => random.Next(2) == 0 ? 'a' : 'b').ToArray());
                int? expected;
                try { expected = Recognize(node, source, 0); }
                catch (InvalidOperationException)
                { Assert.Throws<PegGrammarException>(() => parser.ParsePrefix(source), $"seed={seed}; grammar={node}; source={source}"); continue; }
                var actual = parser.ParsePrefix(source);
                Assert.That(actual.Success, Is.EqualTo(expected.HasValue), $"seed={seed}; grammar={node}; source={source}");
                if (expected.HasValue)
                {
                    Assert.That(actual.Consumed, Is.EqualTo(expected.Value));
                    Assert.That(actual.Value, Is.EqualTo(source[..expected.Value]));
                }
            }
        }
    }
}
