using System.Globalization;

namespace ACM.Curio.Parsing.Tests;

[TestFixture]
public class PegTests
{
    [TestCase("", "", true, 0)]
    [TestCase("hello", "hello", true, 5)]
    [TestCase("hello", "hel", false, 3)]
    [TestCase("hello", "hex", false, 2)]
    [TestCase("hello", "Hello", false, 0)]
    [TestCase("hi", "hi!", false, 2)]
    [TestCase("𐀀", "𐀀", true, 2)]
    [TestCase("a\0b", "a\0b", true, 3)]
    public void LiteralsAreExactAndFullInputIsTheDefault(string literal, string input, bool success, int position)
    {
        var result = Peg.Literal(literal).Parse(input);
        Assert.That(result.Success, Is.EqualTo(success));
        if (success) { Assert.That(result.Value, Is.EqualTo(input)); Assert.That(result.Consumed, Is.EqualTo(position)); Assert.That(result.Error, Is.Null); }
        else { Assert.That(result.Error!.Offset, Is.EqualTo(position)); Assert.That(result.Consumed, Is.Zero); Assert.Throws<InvalidOperationException>(() => _ = result.Value); }
    }

    [TestCase("select", "SeLeCt")]
    [TestCase("𐐀", "𐐨")]
    public void CaseInsensitiveLiteralsUseOrdinalComparisonAndPreserveInput(string literal, string input)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var result = Peg.Literal(literal, ignoreCase: true).Parse(input);
            Assert.That(result.Success, Is.True); Assert.That(result.Value, Is.EqualTo(input));
            Assert.That(Peg.Literal("I", true).Parse("i").Success, Is.True);
            Assert.That(Peg.Literal("select", true).Parse("seLECTx").Error!.Offset, Is.EqualTo(6));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Test]
    public void PrefixParsingIsExplicitAndEndCanAppearInsideTheGrammar()
    {
        var prefix = Peg.Literal("a").ParsePrefix("abc");
        Assert.That(prefix.Success, Is.True); Assert.That(prefix.Value, Is.EqualTo("a")); Assert.That(prefix.Consumed, Is.EqualTo(1));
        Assert.That(Peg.Literal("a").Before(Peg.End()).ParsePrefix("abc").Success, Is.False);
        Assert.That(Peg.End().Parse("").Value, Is.True);
        Assert.That(Peg.End().Parse("a").Error!.Expected, Is.EqualTo(new[] { "end of input" }));
    }

    [Test]
    public void OrderedChoiceCommitsLocallyRatherThanChoosingLongestMatch()
    {
        var parser = Peg.Choice(Peg.Literal("a"), Peg.Literal("ab"));
        Assert.That(parser.Parse("ab").Success, Is.False);
        Assert.That(parser.ParsePrefix("ab").Value, Is.EqualTo("a"));
        Assert.That(Peg.Choice(Peg.Literal("ab"), Peg.Literal("a")).Parse("ab").Value, Is.EqualTo("ab"));
        var completeAlternatives = Peg.Choice(Peg.Literal("a").Before(Peg.End()), Peg.Literal("ab").Before(Peg.End()));
        Assert.That(completeAlternatives.Parse("ab").Value, Is.EqualTo("ab"));
    }

    [Test]
    public void SequenceFailureBacktracksToTheOriginalChoicePosition()
    {
        var first = Peg.Literal("ab").Then(Peg.Literal("x")).Select(pair => pair.Left + pair.Right);
        var second = Peg.Literal("a").Then(Peg.Literal("by")).Select(pair => pair.Left + pair.Right);
        Assert.That(Peg.Choice(first, second).Parse("aby").Value, Is.EqualTo("aby"));
        Assert.That(Peg.Literal("(").After(Peg.Literal("body")).Before(Peg.Literal(")")).Parse("(body)").Value, Is.EqualTo("body"));
    }

    [Test]
    public void ChoiceSnapshotsItsAlternatives()
    {
        PegParser<string>[] alternatives = [Peg.Literal("a"), Peg.Literal("b")];
        var parser = Peg.Choice(alternatives); alternatives[0] = Peg.Literal("z");
        Assert.That(parser.Parse("a").Success, Is.True); Assert.That(parser.Parse("z").Success, Is.False);
    }

    [Test]
    public void OptionalDistinguishesMissingDefaultAndActualNull()
    {
        var number = Peg.Literal("0").Select(_ => 0).Optional();
        Assert.That(number.Parse("0").Value.HasValue, Is.True); Assert.That(number.Parse("0").Value.Value, Is.Zero);
        var missing = number.Parse("").Value;
        Assert.That(missing.HasValue, Is.False); Assert.Throws<InvalidOperationException>(() => _ = missing.Value);
        var actualNull = Peg.Return<string?>(null).Optional().Parse("").Value;
        Assert.That(actualNull.HasValue, Is.True); Assert.That(actualNull.Value, Is.Null);
    }

    [TestCase(0, 0, "aaa", true, 0)]
    [TestCase(0, 2, "aaa", true, 2)]
    [TestCase(1, 3, "aa", true, 2)]
    [TestCase(3, 3, "aa", false, 0)]
    public void RepetitionHonorsBoundsWithoutExtraLookahead(int min, int max, string input, bool success, int consumed)
    {
        var calls = 0;
        var parser = Peg.Character(c => { calls++; return c == 'a'; }, "a").Many(min, max);
        var result = parser.ParsePrefix(input);
        Assert.That(result.Success, Is.EqualTo(success)); Assert.That(result.Consumed, Is.EqualTo(consumed));
        Assert.That(calls, Is.EqualTo(Math.Min(input.Length, max)));
        if (success) Assert.Throws<NotSupportedException>(() => ((IList<char>)result.Value).Add('b'));
    }

    [Test]
    public void RepetitionIsPossessiveAndItsTerminationFailureIsNotAnError()
    {
        Assert.That(Peg.Literal("a").Many().Before(Peg.Literal("a")).Parse("aaa").Success, Is.False);
        var parser = Peg.Literal("ab").Many();
        Assert.That(parser.ParsePrefix("aba").Consumed, Is.EqualTo(2));
        var error = parser.Parse("aba").Error!;
        Assert.That(error.Offset, Is.EqualTo(2)); Assert.That(error.Expected, Is.EqualTo(new[] { "end of input" }));
    }

    [Test]
    public void LookaheadDoesNotConsumeAndDoesNotLeakSpeculativeErrors()
    {
        var look = Peg.Literal("abc").Peek().Then(Peg.AnyCharacter());
        var match = look.ParsePrefix("abc"); Assert.That(match.Consumed, Is.EqualTo(1)); Assert.That(match.Value, Is.EqualTo(("abc", 'a')));
        Assert.That(Peg.Literal("x").Not("not x").After(Peg.AnyCharacter()).Parse("y").Value, Is.EqualTo('y'));
        Assert.That(Peg.Literal("x").Not("not x").ParsePrefix("x").Error!.Expected, Is.EqualTo(new[] { "not x" }));
        var parser = Peg.Literal("abcdef").Not().After(Peg.Literal("z"));
        Assert.That(parser.Parse("abcX").Error!.Offset, Is.Zero);
    }

    [Test]
    public void KeywordBoundariesCanBeExpressedWithNegativeLookahead()
    {
        var continuation = Peg.Character(c => char.IsAsciiLetterOrDigit(c) || c == '_', "identifier continuation");
        var keyword = Peg.Literal("SELECT", true).Before(continuation.Not("keyword boundary"));
        Assert.That(keyword.Parse("select").Success, Is.True);
        Assert.That(keyword.Parse("SELECTED").Error!.Offset, Is.EqualTo(6));
        var identifier = continuation.Many(1).Capture();
        Assert.That(Peg.Choice(keyword, identifier).Parse("SELECTED").Value, Is.EqualTo("SELECTED"));
    }

    [Test]
    public void CaptureAndSpansUseUtf16OffsetsAndDoNotIncludeSurroundingRules()
    {
        var word = Peg.AnyCharacter().Many(2, 2).Capture().Spanned();
        var parser = Peg.Literal("[").After(word).Before(Peg.Literal("]"));
        var value = parser.Parse("[𐀀]").Value;
        Assert.That(value.Value, Is.EqualTo("𐀀")); Assert.That(value.Span, Is.EqualTo(new PegSpan(1, 2))); Assert.That(value.Span.End, Is.EqualTo(3));
        Assert.That(Peg.Return(1).Spanned().Parse("").Value.Span, Is.EqualTo(new PegSpan(0, 0)));
        Assert.That(Peg.Literal("abc").Peek().Capture().ParsePrefix("abc").Value, Is.Empty);
    }

    [Test]
    public void ErrorsChooseFurthestFailureMergeTiesAndDeduplicateExpectations()
    {
        var parser = Peg.Choice(Peg.Literal("abcx"), Peg.Literal("abcy"), Peg.Literal("z"), Peg.Literal("abcx"));
        var result = parser.Parse("abc!");
        Assert.That(result.Error!.Offset, Is.EqualTo(3));
        Assert.That(result.Error.Expected, Is.EqualTo(new[] { "'abcx'", "'abcy'" }));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)result.Error.Expected).Add("bad"));
        Assert.That(result.Error.ToString(), Does.Contain("line 1, column 4 (offset 3)"));
    }

    [Test]
    public void LabelsReplaceStartFailuresButKeepDeeperInformation()
    {
        var parser = Peg.Literal("abc").Label("identifier");
        Assert.That(parser.Parse("z").Error!.Expected, Is.EqualTo(new[] { "identifier" }));
        Assert.That(parser.Parse("ab!").Error!.Expected, Is.EqualTo(new[] { "'abc'" }));
        var recovered = Peg.Choice(Peg.Literal("abcdef"), Peg.Literal("a")).Before(Peg.Literal("!"));
        Assert.That(recovered.Parse("abcX").Error!.Offset, Is.EqualTo(1));
    }

    [TestCase("a\nb", 2, 1)]
    [TestCase("a\rb", 2, 1)]
    [TestCase("a\r\nb", 2, 1)]
    [TestCase("𐀀b", 1, 3)]
    [TestCase("a\r\nb\nc", 3, 1)]
    public void DiagnosticsReportLineColumnAndUtf16Offset(string input, int line, int column)
    {
        var prefix = input[..^1]; var result = Peg.Literal(prefix).After(Peg.Fail<string>("example")).Parse(input);
        Assert.That(result.Error!.Offset, Is.EqualTo(prefix.Length)); Assert.That(result.Error.Line, Is.EqualTo(line)); Assert.That(result.Error.Column, Is.EqualTo(column));
    }

    [Test]
    public void InvalidArgumentsAreNotSyntaxFailures()
    {
        Assert.Throws<ArgumentNullException>(() => Peg.Literal(null!));
        Assert.Throws<ArgumentNullException>(() => Peg.Character(null!, "character"));
        Assert.Throws<ArgumentException>(() => Peg.Character(_ => true, " "));
        Assert.Throws<ArgumentException>(() => Peg.Choice<string>());
        Assert.Throws<ArgumentNullException>(() => Peg.Choice<string>([null!]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Peg.AnyCharacter().Many(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Peg.AnyCharacter().Many(2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Peg.AnyCharacter().Many(0, -1));
        Assert.Throws<ArgumentNullException>(() => Peg.Literal("x").Parse(null!));
        Assert.Throws<ArgumentNullException>(() => Peg.Literal("x").Select<string>(null!));
        Assert.Throws<ArgumentNullException>(() => Peg.Literal("x").Then<string>(null!));
        Assert.Throws<ArgumentException>(() => Peg.Rule<string>("broken", _ => null!));
    }
}
