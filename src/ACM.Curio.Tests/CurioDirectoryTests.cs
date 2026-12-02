namespace ACM.Curio.Tests;

[TestFixture]
public class CurioDirectoryTests
{
    string _root = "";
    string DatabasePath => Path.Combine(_root, "nested", "database");
    string PrimaryPath => Path.Combine(DatabasePath, "primary.dat");

    [SetUp]
    public void Setup()
    {
        _root = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-directory-{Guid.NewGuid():N}");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void OpenCreatesDirectoryWithoutCreatingFiles()
    {
        var directory = CurioDirectory.Open(DatabasePath);
        Assert.That(directory.DirectoryPath, Is.EqualTo(Path.GetFullPath(DatabasePath)));
        Assert.That(Directory.Exists(DatabasePath), Is.True);
        Assert.That(Directory.GetFileSystemEntries(DatabasePath), Is.Empty);
    }

    [Test]
    public void OpenResolvesRelativePath()
    {
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, DatabasePath);
        var directory = CurioDirectory.Open(relative);
        Assert.That(directory.DirectoryPath, Is.EqualTo(Path.GetFullPath(DatabasePath)));
    }

    [Test]
    public void OpenPrimaryFileCreatesEmptyPrimaryDat()
    {
        var directory = CurioDirectory.Open(DatabasePath);
        using var primary = directory.OpenPrimaryFile();
        Assert.That(primary.PageCount, Is.Zero);
        Assert.That(primary.Length, Is.Zero);
        Assert.That(Directory.GetFiles(DatabasePath), Is.EqualTo(new[] { PrimaryPath }));
    }

    [Test]
    public void PrimaryFileCanBeReopenedWithIdenticalPageBytes()
    {
        var directory = CurioDirectory.Open(DatabasePath);
        byte[] expected;
        using (var primary = directory.OpenPrimaryFile())
        {
            var page = primary.Append();
            page.WriteDataTo(memory => "DIRECTORY"u8.CopyTo(memory.Span));
            expected = page.Mem.ToArray();
            primary.Write(page);
            primary.Flush();
        }

        var reopenedDirectory = CurioDirectory.Open(DatabasePath);
        using var reopened = reopenedDirectory.OpenPrimaryFile();
        Assert.That(reopened.PageCount, Is.EqualTo(1));
        Assert.That(reopened.Read(0).Mem.ToArray(), Is.EqualTo(expected));
    }

    [Test]
    public void ReturnedPrimaryFileIsExclusiveUntilCallerDisposesIt()
    {
        var directory = CurioDirectory.Open(DatabasePath);
        var otherDirectory = CurioDirectory.Open(DatabasePath);
        using (var primary = directory.OpenPrimaryFile())
        {
            Assert.Throws<IOException>(() =>
            {
                using var other = otherDirectory.OpenPrimaryFile();
            });
        }

        using var reopened = otherDirectory.OpenPrimaryFile();
        Assert.That(reopened.PageCount, Is.Zero);
    }

    [Test]
    public void ExistingUnrelatedFilesArePreserved()
    {
        Directory.CreateDirectory(DatabasePath);
        var notes = Path.Combine(DatabasePath, "notes.txt");
        File.WriteAllText(notes, "keep me");
        var directory = CurioDirectory.Open(DatabasePath);
        using var primary = directory.OpenPrimaryFile();
        Assert.That(File.ReadAllText(notes), Is.EqualTo("keep me"));
    }

    [Test]
    public void ExistingFileIsNotAcceptedAsDirectory()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "existing.db");
        File.WriteAllBytes(path, new byte[] { 42 });
        Assert.Throws<IOException>(() => CurioDirectory.Open(path));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(new byte[] { 42 }));
    }

    [Test]
    public void InvalidPrimaryFileIsNotTruncatedOrLeftLocked()
    {
        var directory = CurioDirectory.Open(DatabasePath);
        File.WriteAllBytes(PrimaryPath, new byte[] { 42 });
        Assert.Throws<CurioException>(() =>
        {
            using var primary = directory.OpenPrimaryFile();
        });
        Assert.That(File.ReadAllBytes(PrimaryPath), Is.EqualTo(new byte[] { 42 }));
        using var unlocked = File.Open(PrimaryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public void BlankDirectoryPathIsRejected(string? path)
    {
        Assert.That(() => CurioDirectory.Open(path!), Throws.InstanceOf<ArgumentException>());
        Assert.That(Directory.Exists(_root), Is.False);
    }
}
