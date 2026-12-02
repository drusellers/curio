using System.Data.Common;

namespace ACM.Curio.Tests;

[TestFixture]
public class CurioConnectionTests
{
    string _root = "";
    string DatabaseDirectory => Path.Combine(_root, "nested", "database");
    string PrimaryPath => Path.Combine(DatabaseDirectory, "primary.dat");

    static string ConnectionString(string path) =>
        new DbConnectionStringBuilder { ["Data Source"] = path }.ConnectionString;

    [SetUp]
    public void Setup()
    {
        _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-connection-{Guid.NewGuid():N}");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void CreatesDatabaseDirectoryAndEmptyPrimaryFile()
    {
        using var connection = CurioConnection.Open(ConnectionString(DatabaseDirectory));
        Assert.That(connection.DirectoryPath, Is.EqualTo(Path.GetFullPath(DatabaseDirectory)));
        Assert.That(connection.PageCount, Is.Zero);
        Assert.That(connection.Length, Is.Zero);
        Assert.That(File.Exists(PrimaryPath), Is.True);
        Assert.That(Directory.GetFiles(DatabaseDirectory), Is.EqualTo(new[] { PrimaryPath }));
    }

    [Test]
    public void RelativeDirectoryResolvesAgainstWorkingDirectory()
    {
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, DatabaseDirectory);
        using var connection = CurioConnection.Open(ConnectionString(relative));
        Assert.That(connection.DirectoryPath, Is.EqualTo(Path.GetFullPath(DatabaseDirectory)));
        Assert.That(File.Exists(PrimaryPath), Is.True);
    }

    [Test]
    public void ReopenPreservesPageBytesWithoutTruncation()
    {
        byte[] expected;
        using (var connection = CurioConnection.Open(ConnectionString(DatabaseDirectory)))
        {
            var page = connection.Append();
            page.WriteDataTo(memory => "CURIO"u8.CopyTo(memory.Span));
            expected = page.Mem.ToArray();
            connection.Write(page);
            connection.Flush();
        }

        using var reopened = CurioConnection.Open(ConnectionString(DatabaseDirectory));
        Assert.That(reopened.PageCount, Is.EqualTo(1));
        Assert.That(reopened.Length, Is.EqualTo(CurioPage.PageSize));
        Assert.That(reopened.Read(0).Mem.ToArray(), Is.EqualTo(expected));
    }

    [Test]
    public async Task AsyncConnectionPersistsAndReadsPages()
    {
        byte[] expected;
        using (var connection = await CurioConnection.OpenAsync(ConnectionString(DatabaseDirectory)))
        {
            var page = await connection.AppendAsync();
            page.WriteDataTo(memory => "ASYNC"u8.CopyTo(memory.Span));
            expected = page.Mem.ToArray();
            await connection.WriteAsync(page);
            await connection.FlushAsync();
        }

        using var reopened = await CurioConnection.OpenAsync(ConnectionString(DatabaseDirectory));
        Assert.That(reopened.PageCount, Is.EqualTo(1));
        Assert.That((await reopened.ReadAsync(0)).Mem.ToArray(), Is.EqualTo(expected));
    }

    [Test]
    public void SecondConnectionIsRejectedUntilFirstIsDisposed()
    {
        var first = CurioConnection.Open(ConnectionString(DatabaseDirectory));
        try
        {
            Assert.Throws<IOException>(() =>
            {
                using var second = CurioConnection.Open(ConnectionString(DatabaseDirectory));
            });
        }
        finally
        {
            first.Dispose();
            first.Dispose();
        }

        using var reopened = CurioConnection.Open(ConnectionString(DatabaseDirectory));
        Assert.That(reopened.PageCount, Is.Zero);
    }

    [Test]
    public void ExistingFileCannotBeUsedAsDatabaseDirectory()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "old.db");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        Assert.Throws<IOException>(() =>
        {
            using var connection = CurioConnection.Open(ConnectionString(path));
        });
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    [Test]
    public void MalformedPrimaryFileIsRejectedWithoutChangingItsBytes()
    {
        Directory.CreateDirectory(DatabaseDirectory);
        File.WriteAllBytes(PrimaryPath, new byte[] { 42 });
        Assert.Throws<CurioException>(() =>
        {
            using var connection = CurioConnection.Open(ConnectionString(DatabaseDirectory));
        });
        Assert.That(File.ReadAllBytes(PrimaryPath), Is.EqualTo(new byte[] { 42 }));
        using var unlocked = File.Open(PrimaryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Test]
    public void ExistingDirectoryAndUnrelatedFilesArePreserved()
    {
        Directory.CreateDirectory(DatabaseDirectory);
        var unrelated = Path.Combine(DatabaseDirectory, "notes.txt");
        File.WriteAllText(unrelated, "keep me");
        using var connection = CurioConnection.Open(ConnectionString(DatabaseDirectory));
        Assert.That(File.ReadAllText(unrelated), Is.EqualTo("keep me"));
    }

    [Test]
    public void QuotedDirectoryCanContainSpacesAndSemicolons()
    {
        var path = Path.Combine(_root, "my database;one");
        using var connection = CurioConnection.Open(ConnectionString(path));
        Assert.That(File.Exists(Path.Combine(path, "primary.dat")), Is.True);
    }

    [Test]
    public void DataSourceKeyIsCaseInsensitive()
    {
        var builder = new DbConnectionStringBuilder { ["data source"] = DatabaseDirectory };
        using var connection = CurioConnection.Open(builder.ConnectionString);
        Assert.That(File.Exists(PrimaryPath), Is.True);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    [TestCase("Data Source=")]
    [TestCase("Data Source=\" \"")]
    [TestCase("Timeout=5")]
    [TestCase("not a connection string")]
    [TestCase("Data Source=\"unterminated")]
    public void InvalidConnectionStringsAreRejectedBeforeCreatingDirectories(string? connectionString)
    {
        Assert.That(() => CurioConnection.Open(connectionString!), Throws.InstanceOf<ArgumentException>());
        Assert.That(Directory.Exists(_root), Is.False);
    }

    [Test]
    public void UnknownOptionsAreRejectedBeforeCreatingDirectories()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            using var connection = CurioConnection.Open(ConnectionString(DatabaseDirectory) + ";Timeout=5");
        });
        Assert.That(Directory.Exists(_root), Is.False);
    }

    [Test]
    public void CancelledOpenDoesNotCreateDirectories()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            using var connection = await CurioConnection.OpenAsync(ConnectionString(DatabaseDirectory), cancellation.Token);
        });
        Assert.That(Directory.Exists(_root), Is.False);
    }
}
