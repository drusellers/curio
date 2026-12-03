namespace ACM.Curio.Parsing.Tests;

[TestFixture]
public class PackratTests
{
    [Test]
    public void SuccessesAreMemoizedAcrossBacktrackingAlternatives()
    {
        var calls = 0;
        var shared = Peg.Literal("a").Select(value => { calls++; return value; });
        var parser = Peg.Choice(shared.Before(Peg.Literal("x")), shared.Before(Peg.Literal("y")));
        var result = parser.Parse("ay");
        Assert.That(result.Success, Is.True); Assert.That(calls, Is.EqualTo(1));
        Assert.That(result.Statistics.MemoHits, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Statistics.RuleEvaluations, Is.EqualTo(result.Statistics.MemoEntries));
        Assert.That(result.Statistics.Evaluations, Is.EqualTo(result.Statistics.RuleEvaluations + result.Statistics.MemoHits));
    }

    [Test]
    public void FailuresAreMemoizedWithTheirDiagnostics()
    {
        var calls = 0;
        var shared = Peg.Character(c => { calls++; return c == 'a'; }, "a");
        var result = Peg.Choice(shared.Label("first"), shared.Label("second")).Parse("x");
        Assert.That(result.Success, Is.False); Assert.That(calls, Is.EqualTo(1));
        Assert.That(result.Error!.Expected, Is.EqualTo(new[] { "first", "second" }));
        Assert.That(result.Statistics.MemoHits, Is.EqualTo(1));
    }

    [Test]
    public void OffsetsAndParseInvocationsHaveSeparateMemoEntries()
    {
        var calls = 0;
        var parser = Peg.Character(c => { calls++; return c == 'a'; }, "a").Many();
        Assert.That(parser.Parse("aaa").Value.Count, Is.EqualTo(3)); Assert.That(calls, Is.EqualTo(3));
        Assert.That(parser.Parse("aa").Value.Count, Is.EqualTo(2)); Assert.That(calls, Is.EqualTo(5));
        Assert.That(parser.Parse("b").Success, Is.False); Assert.That(calls, Is.EqualTo(6));
        Assert.That(parser.Parse("").Success, Is.True);
    }

    [Test]
    public void LookaheadReusesTheSameMemoWithoutCorruptingConsumption()
    {
        var calls = 0;
        var token = Peg.Literal("ab").Select(value => { calls++; return value; });
        var result = token.Peek().After(token).Parse("ab");
        Assert.That(result.Value, Is.EqualTo("ab")); Assert.That(result.Consumed, Is.EqualTo(2));
        Assert.That(calls, Is.EqualTo(1)); Assert.That(result.Statistics.MemoHits, Is.GreaterThan(0));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(5)]
    public void ConsumingRecursiveRulesWork(int depth)
    {
        var parser = Peg.Rule<int>("parentheses", self => Peg.Choice(
            Peg.Literal("(").After(self).Before(Peg.Literal(")")).Select(value => value + 1), Peg.Literal("x").Select(_ => 0)));
        Assert.That(parser.Parse(new string('(', depth) + "x" + new string(')', depth)).Value, Is.EqualTo(depth));
    }

    [Test]
    public void DirectIndirectAndNullableLeftRecursionAreGrammarErrors()
    {
        var direct = Peg.Rule<string>("direct", self => self);
        Assert.That(Assert.Throws<PegGrammarException>(() => direct.Parse(""))!.Message, Does.Contain("Left recursion"));
        var indirect = Peg.Rule<string>("outer", self => Peg.Rule<string>("inner", _ => self));
        Assert.Throws<PegGrammarException>(() => indirect.Parse("a"));
        var nullable = Peg.Rule<string>("nullable", self => Peg.Literal("a").Optional().After(self));
        Assert.Throws<PegGrammarException>(() => nullable.Parse(""));
        var lookahead = Peg.Rule<string>("peek", self => self.Peek());
        Assert.Throws<PegGrammarException>(() => lookahead.Parse("x"));
    }

    [Test]
    public void IncompleteRecursiveDefinitionFailsExplicitlyRatherThanDereferencingNull()
    {
        Assert.That(Assert.Throws<PegGrammarException>(() => Peg.Rule<string>("early", self =>
        { self.Parse(""); return self; }))!.Message, Does.Contain("definition completed"));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void NullableRepeatedParsersAreRejectedEvenWithAFiniteBound(int kind)
    {
        var parser = kind switch
        {
            0 => Peg.Return("").Many(max: 1),
            1 => Peg.Literal("x").Optional().Select(_ => "").Many(),
            2 => Peg.Literal("x").Peek().Many(),
            _ => Peg.Literal("y").Not().Select(_ => "").Many(),
        };
        Assert.That(Assert.Throws<PegGrammarException>(() => parser.ParsePrefix("x"))!.Message, Does.Contain("without consuming"));
        Assert.That(Peg.Return(1).Many(max: 0).Parse("").Value, Is.Empty);
    }

    [Test]
    public void InputLimitsAreInclusiveAndEmptyInputCanBeAllowedAlone()
    {
        Assert.That(Peg.Literal("a").Parse("a", new PegOptions(MaxInputLength: 1)).Success, Is.True);
        Assert.That(Assert.Throws<PegLimitException>(() => Peg.Literal("ab").Parse("ab", new PegOptions(MaxInputLength: 1)))!.Kind, Is.EqualTo(PegLimitKind.InputLength));
        Assert.That(Peg.Return(1).Parse("", new PegOptions(MaxInputLength: 0)).Value, Is.EqualTo(1));
    }

    [TestCase(PegLimitKind.MemoEntries)]
    [TestCase(PegLimitKind.Evaluations)]
    public void MemoAndWorkBudgetsHaveExactBoundaries(PegLimitKind kind)
    {
        var parser = Peg.AnyCharacter().Many(2, 2);
        var exact = kind == PegLimitKind.MemoEntries ? new PegOptions(MaxMemoEntries: 3) : new PegOptions(MaxEvaluations: 3);
        var low = kind == PegLimitKind.MemoEntries ? exact with { MaxMemoEntries = 2 } : exact with { MaxEvaluations = 2 };
        Assert.That(parser.Parse("ab", exact).Success, Is.True);
        Assert.That(Assert.Throws<PegLimitException>(() => parser.Parse("ab", low))!.Kind, Is.EqualTo(kind));
        Assert.That(parser.Parse("ab").Success, Is.True); // An aborted session never poisons the grammar.
    }

    [Test]
    public void CachedReadsCountAgainstTheWorkBudgetToo()
    {
        var node = Peg.Fail<string>("shared");
        var parser = Peg.Choice(Enumerable.Repeat(node, 20).ToArray());
        var error = Assert.Throws<PegLimitException>(() => parser.Parse("", new PegOptions(MaxEvaluations: 5)));
        Assert.That(error!.Kind, Is.EqualTo(PegLimitKind.Evaluations));
    }

    [Test]
    public void DepthBudgetStopsConsumingRecursionAndCanBeRaisedWithinTheHardCeiling()
    {
        var node = Peg.Rule<string>("consume", self => Peg.Choice(Peg.Literal("a").After(self), Peg.Literal("z")));
        var text = new string('a', 12) + "z";
        Assert.That(Assert.Throws<PegLimitException>(() => node.Parse(text, new PegOptions(MaxDepth: 16)))!.Kind, Is.EqualTo(PegLimitKind.Depth));
        Assert.That(node.Parse(text, new PegOptions(MaxDepth: 256)).Success, Is.True);
        Assert.That(Peg.Return(1).Parse("", new PegOptions(MaxDepth: 1)).Success, Is.True);
    }

    [TestCase(-1, 1, 1, 1)]
    [TestCase(1, 0, 1, 1)]
    [TestCase(1, 1, 0, 1)]
    [TestCase(1, 1, 1, 0)]
    [TestCase(1, 1, 1, 257)]
    public void InvalidLimitsAreConfigurationErrors(int input, int memo, int work, int depth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Peg.Return(1).Parse("", new PegOptions(input, memo, work, depth)));
    }

    [Test]
    public void CancellationIsCheckedBeforeWorkAndBetweenEvaluations()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Peg.Return(1).Parse("", cancellationToken: cancelled.Token));
        using var during = new CancellationTokenSource();
        var parser = Peg.Character(c => { during.Cancel(); return true; }, "any").Many();
        Assert.Throws<OperationCanceledException>(() => parser.Parse("abc", cancellationToken: during.Token));
        Assert.That(parser.Parse("abc").Success, Is.True);
    }

    [Test]
    public void SemanticExceptionsPropagateWithoutLeavingSharedParseState()
    {
        var shouldThrow = true;
        var parser = Peg.Literal("a").Select(value => shouldThrow ? throw new FormatException("semantic action") : value);
        Assert.Throws<FormatException>(() => parser.Parse("a")); shouldThrow = false;
        Assert.That(parser.Parse("a").Value, Is.EqualTo("a"));
    }

    [Test]
    public void SharedRecursiveFailureAvoidsExponentialReevaluation()
    {
        var node = Peg.Rule<string>("shared suffix", self =>
        {
            var prefix = Peg.Literal("a").After(self);
            return Peg.Choice(prefix.Before(Peg.Literal("x")), prefix.Before(Peg.Literal("y")), Peg.Literal("z"));
        });
        var small = node.Parse(new string('a', 8) + "z", new PegOptions(MaxDepth: 256));
        var large = node.Parse(new string('a', 16) + "z", new PegOptions(MaxDepth: 256));
        Assert.That(small.Success || large.Success, Is.False);
        Assert.That(large.Statistics.MemoHits, Is.GreaterThan(16));
        Assert.That(large.Statistics.RuleEvaluations, Is.LessThan(400));
        Assert.That(large.Statistics.Evaluations, Is.LessThan(3 * small.Statistics.Evaluations));
        Assert.That(large.Error!.Offset, Is.EqualTo(17));
    }

    [Test]
    public async Task OneImmutableGrammarCanBeUsedByIndependentParallelSessions()
    {
        var parser = Peg.Character(char.IsAsciiDigit, "digit").Many(1).Capture();
        var values = await Task.WhenAll(Enumerable.Range(0, 100).Select(value => Task.Run(() => parser.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        Assert.That(values.All(value => value.Success && value.Statistics.MemoHits == 0), Is.True);
        Assert.That(values.Select(value => value.Value), Is.EqualTo(Enumerable.Range(0, 100).Select(value => value.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }
}
