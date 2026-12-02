namespace ACM.Curio.Tests;

[TestFixture]
public class CurioPageTests
{
    [Test]
    public void PageNumbersMapToPredictableNonOverlappingOffsets()
    {
        var p1 = CurioPage.CalculateOffset(0u);
        var p2 = CurioPage.CalculateOffset(1u);
        var p3 = CurioPage.CalculateOffset(2u);
        
        Assert.That(p1.Start, Is.EqualTo(0));
        Assert.That(p1.End, Is.EqualTo(p2.Start));
        Assert.That(p2.End, Is.EqualTo(p3.Start));
    }
}