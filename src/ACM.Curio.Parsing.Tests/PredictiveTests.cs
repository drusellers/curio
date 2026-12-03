namespace ACM.Curio.Parsing.Tests;

[TestFixture]
public class PredictiveTests
{
    [TestCase("", 0, true, 0)]
    [TestCase("a", 1, true, 1)]
    [TestCase("a,a", 1, true, 3)]
    [TestCase("a,", 1, false, 2)]
    [TestCase("a,x", 1, false, 2)]
    public void SeparatedListsRequireAnItemAfterARecognizedSeparator(string source, int min, bool success, int offset)
    {
        var result = Peg.Literal("a").SeparatedBy(Peg.Literal(","), min).Parse(source);
        Assert.That(result.Success, Is.EqualTo(success));
        Assert.That(success ? result.Consumed : result.Error!.Offset, Is.EqualTo(offset));
    }
    [Test]
    public void BoundsAndImmutabilityArePreserved()
    {
        var parser = Peg.Literal("a").SeparatedBy(Peg.Literal(","), 0, 2);
        var result = parser.ParsePrefix("a,a,a"); Assert.That(result.Consumed, Is.EqualTo(3));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)result.Value).Add("x"));
        Assert.That(Peg.Literal("a").SeparatedBy(Peg.Literal(","), max: 0).Parse("").Value, Is.Empty);
        Assert.That(Peg.Literal("a").SeparatedBy(Peg.Literal(","), min: 3).Parse("a,a").Success, Is.False);
        Assert.Throws<ArgumentOutOfRangeException>(() => Peg.Literal("a").SeparatedBy(Peg.Literal(","), 2, 1));
    }
    [Test]
    public void PredictiveRepetitionDoesNotSwallowIntroducedMalformedBodies()
    {
        var marker = Peg.Literal("+"); var body = marker.After(Peg.Literal("a"));
        Assert.That(body.ManyWhile(marker).Parse("+a+a").Value.Count, Is.EqualTo(2));
        Assert.That(body.ManyWhile(marker).Parse("+a+").Error!.Offset, Is.EqualTo(3));
        Assert.That(body.ManyWhile(marker, 1).ParsePrefix("+a+a").Consumed, Is.EqualTo(2));
        Assert.That(body.ManyWhile(marker, 0).ParsePrefix("+a").Value, Is.Empty);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.ManyWhile(marker, -1));
    }
    [Test]
    public void NullableItemsSeparatorsAndPredictiveBodiesAreGrammarFaults()
    {
        Assert.Throws<PegGrammarException>(() => Peg.Return("a").SeparatedBy(Peg.Literal(",")).Parse(""));
        Assert.Throws<PegGrammarException>(() => Peg.Literal("a").SeparatedBy(Peg.Return(",")).Parse("a"));
        Assert.Throws<PegGrammarException>(() => Peg.Return("a").ManyWhile(Peg.Return(true)).Parse(""));
        Assert.That(new PegOption<string?>(null).HasValue, Is.True);
    }
}
