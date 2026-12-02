namespace ACM.Curio.Tests;

public abstract class BaseCurioTests
{
    protected string DbFileName = "";
    
    [SetUp]
    public void Setup()
    {
        DbFileName = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"curio-{Guid.NewGuid():N}.db");
    }

    [TearDown]
    public void TearDown()
    {
        File.Delete(DbFileName);
    }
}