using System.Text;
using NUnit.Framework;

namespace ACM.Curio.Tests;

[TestFixture]
public class CurioFileTests: BaseCurioTests
{
    [Test]
    public void NewFileStartsWithZeroPages()
    {
        using var file = CurioFile.Open(DbFileName);
        Assert.That(file.PageCount, Is.EqualTo(0));
    }
    
    [Test]
    public async Task NewFileStartsWithZeroPages_Async()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        Assert.That(file.PageCount, Is.EqualTo(0));
    }
    
    [Test]
    public void DoubleDisposeSafe()
    {
        var file = CurioFile.Open(DbFileName);
        file.Dispose();
        file.Dispose();
    }

    [Test]
    public void AppendingPageReturnsFirstPageNumberAndIncrementsPageCount()
    {
        using var file = CurioFile.Open(DbFileName);
        var pageOne = file.Append();
        
        Assert.That(pageOne.PageNumber, Is.EqualTo((PageNumber)0));
        Assert.That(file.PageCount, Is.EqualTo(1));

        var pageTwo = file.Append();
        Assert.That(pageTwo.PageNumber, Is.EqualTo((PageNumber)1));
        Assert.That(file.PageCount, Is.EqualTo(2));
    }
    
    [Test]
    public async Task AppendingPageReturnsFirstPageNumberAndIncrementsPageCount_Async()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        var pageOne = await file.AppendAsync();
        
        Assert.That(pageOne.PageNumber, Is.EqualTo((PageNumber)0));
        Assert.That(file.PageCount, Is.EqualTo(1));

        var pageTwo = await file.AppendAsync();
        Assert.That(pageTwo.PageNumber, Is.EqualTo((PageNumber)1));
        Assert.That(file.PageCount, Is.EqualTo(2));
    }

    [Test]
    public void NewlyAppendedPagePayloadIsAllZeros()
    {
        using var file = CurioFile.Open(DbFileName);
        var pageOne = file.Append();
        Assert.That(pageOne.MemoryLength, Is.EqualTo(CurioPage.PageSize));
        Assert.That(pageOne.Payload().ToArray().All(b => b == 0), Is.True);
        Assert.That(pageOne.PageNumber, Is.EqualTo(new PageNumber(0)));
        
        var pageTwo = file.Append();
        Assert.That(pageTwo.MemoryLength, Is.EqualTo(CurioPage.PageSize));
        Assert.That(pageTwo.Payload().ToArray().All(b => b == 0), Is.True);
        Assert.That(pageTwo.PageNumber, Is.EqualTo(new PageNumber(1)));
    }
    
    [Test]
    public async Task NewlyAppendedPagePayloadIsAllZeros_Async()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        var pageOne = await file.AppendAsync();
        Assert.That(pageOne.MemoryLength, Is.EqualTo(CurioPage.PageSize));
        Assert.That(pageOne.Payload().ToArray().All(b => b == 0), Is.True);
        Assert.That(pageOne.PageNumber, Is.EqualTo(new PageNumber(0)));
        
        var pageTwo = await file.AppendAsync();
        Assert.That(pageTwo.MemoryLength, Is.EqualTo(CurioPage.PageSize));
        Assert.That(pageTwo.Payload().ToArray().All(b => b == 0), Is.True);
        Assert.That(pageTwo.PageNumber, Is.EqualTo(new PageNumber(1)));
    }
    
    [Test]
    public void OnePageWritesGrowsByPageSize()
    {
        using var file = CurioFile.Open(DbFileName);
        file.Append();
        file.Flush();
        var fi1 = new FileInfo(DbFileName);
        Assert.That(fi1.Length, Is.EqualTo(CurioPage.PageSize));
        
        file.Append();
        file.Flush();
        
        var fi2 = new FileInfo(DbFileName);
        Assert.That(fi2.Length, Is.EqualTo(CurioPage.PageSize*2));
    }
    
    [Test]
    public async Task OnePageWritesGrowsByPageSize_Async()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        await file.AppendAsync();
        await file.FlushAsync();
        var fi1 = new FileInfo(DbFileName);
        Assert.That(fi1.Length, Is.EqualTo(CurioPage.PageSize));
        
        await file.AppendAsync();
        await file.FlushAsync();
        
        var fi2 = new FileInfo(DbFileName);
        Assert.That(fi2.Length, Is.EqualTo(CurioPage.PageSize*2));
    }

    [Test]
    public void InvalidPageNumbersAreRejectedWithoutGrowingTheFile()
    {
        using var file = CurioFile.Open(DbFileName);
        var startLength = file.Length;
        
        Assert.Throws<CurioException>(() =>
        {
            // pages yet
            var page = file.Read(0);
        });
        Assert.Throws<CurioException>(() =>
        {
            var page = file.Read(1);
        });
        
        // unsigned - negatives not possible
        
        var endLength = file.Length;
        
        Assert.That(startLength, Is.EqualTo(endLength));
    }

    [Test]
    public void MalformedFileLengthIsRejected()
    {
        using (var file = File.Create(DbFileName))
        {
            file.WriteByte(1);    
        }
        
        Assert.Throws<CurioException>(() =>
        {
            using var file = CurioFile.Open(DbFileName);
        });
    }

    [Test]
    public void DisposingStorageReleasesTheFileResource()
    {
        using (CurioFile.Open(DbFileName))
        {
            Assert.Throws<IOException>(() =>
            {
                File.Open(DbFileName, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
            });

        }
        
        File.Open(DbFileName, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
    }
    
    [Test]
    public async Task DisposingStorageReleasesTheFileResource_Async()
    {
        using (await CurioFile.OpenAsync(DbFileName))
        {
            Assert.Throws<IOException>(() =>
            {
                File.Open(DbFileName, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
            });

        }
        
        File.Open(DbFileName, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
    }
    
    [Test]
    public void WrittenPageCanBeReadBackUnchanged()
    {
        using (var file = CurioFile.Open(DbFileName))
        {
            var page = file.Append();
            page.WriteDataTo(m =>
            {
                var data = "DRU"u8.ToArray();
                var span = new Span<byte>(data);
                span.CopyTo(m.Span);
            });
            
            file.Write(page);
            file.Flush();
        }
        
        using (var file = CurioFile.Open(DbFileName))
        {
            var page = file.Read(0);
            Assert.That(page.PageNumber, Is.EqualTo((PageNumber)0));

            var payload = page.Payload();
            Assert.That(payload.Span[0], Is.EqualTo((byte)'D'));
            Assert.That(payload.Span[1], Is.EqualTo((byte)'R'));
            Assert.That(payload.Span[2], Is.EqualTo((byte)'U'));
        }
    }
    
    [Test]
    public async Task WrittenPageCanBeReadBackUnchanged_Async()
    {
        using (var file =await  CurioFile.OpenAsync(DbFileName))
        {
            var page = await file.AppendAsync();
            page.WriteDataTo(m =>
            {
                var data = Encoding.UTF8.GetBytes("DRU");
                var span = new Span<byte>(data);
                span.CopyTo(m.Span);
            });
            
            await file.WriteAsync(page);
            await file.FlushAsync();
        }
        
        using (var file = await CurioFile.OpenAsync(DbFileName))
        {
            var page = await file.ReadAsync(0);
            Assert.That(page.PageNumber, Is.EqualTo((PageNumber)0));
            
            var payload = page.Payload();
            Assert.That(payload.Span[0], Is.EqualTo((byte)'D'));
            Assert.That(payload.Span[1], Is.EqualTo((byte)'R'));
            Assert.That(payload.Span[2], Is.EqualTo((byte)'U'));
        }
    }
    
    [Test]
    public void RejectBadPageSizes()
    {
        using var file = CurioFile.Open(DbFileName);
        

        var ex = Assert.Throws<CurioException>(() =>
        {
            var page = new CurioPage(0, new Memory<byte>(new byte[9]));
        });
        Assert.That(ex.Message, Is.EqualTo("Bad Buffer"));
    }
    
    [Test]
    public void RejectBadPageNumber()
    {
        using var file = CurioFile.Open(DbFileName);

        var m = CurioPage.CreatePageMemory(1);
        var page = new CurioPage(1, m);

        Assert.Throws<CurioException>(() =>
        {
            file.Write(page);
        });
    }
}
