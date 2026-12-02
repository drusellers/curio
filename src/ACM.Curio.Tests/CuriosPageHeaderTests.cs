namespace ACM.Curio.Tests;

[TestFixture]
public class CuriosPageHeaderTests: BaseCurioTests
{
    [Test]
    public void CreateBytes()
    {
        var x = new CurioPageHeader
        {
            PageNumber = 1,
            PageKind = CurioPageHeader.CurioPageKind.Empty,
            Reserved = 0
        };
        var bytes = x.ToMemory();
    }
    
    [Test]
    public void NewlyAppendedPageHasValidHeader()
    {
        using var file = CurioFile.Open(DbFileName);
        
        // Create a fresh page and inspect raw bytes, not only CurioPage properties.
        var pageOne = file.Append();
        var pageOneHeaderBytes = pageOne.Mem.Span;
        
        // MAGIC
        Assert.That(pageOneHeaderBytes[0], Is.EqualTo(0x43));
        Assert.That(pageOneHeaderBytes[1], Is.EqualTo(0x55));
        Assert.That(pageOneHeaderBytes[2], Is.EqualTo(0x52));
        Assert.That(pageOneHeaderBytes[3], Is.EqualTo(0x30));
        
        
        // Version 1
        Assert.That(pageOneHeaderBytes[4], Is.EqualTo(0));
        Assert.That(pageOneHeaderBytes[5], Is.EqualTo(1));
        
        // kind Empty,
        Assert.That(pageOneHeaderBytes[6], Is.EqualTo(0));
        
        // reserved zero,
        Assert.That(pageOneHeaderBytes[7], Is.EqualTo(0));
        
        // and the expected page number (ZERO).
        Assert.That(pageOneHeaderBytes[8], Is.EqualTo(0));
        Assert.That(pageOneHeaderBytes[9], Is.EqualTo(0));
        Assert.That(pageOneHeaderBytes[10], Is.EqualTo(0));
        Assert.That(pageOneHeaderBytes[11], Is.EqualTo(0));

        var pageTwo = file.Append();
        var pageTwoHeaderBytes = pageTwo.Mem.Span;
        // and the expected page number (ONE).
        Assert.That(pageTwoHeaderBytes[8], Is.EqualTo(0));
        Assert.That(pageTwoHeaderBytes[9], Is.EqualTo(0));
        Assert.That(pageTwoHeaderBytes[10], Is.EqualTo(0));
        Assert.That(pageTwoHeaderBytes[11], Is.EqualTo(1));
    }

    [Test]
    public void HeaderAndPayloadSurviveRoundTrip()
    {
        byte[] newData = [1, 3, 3, 7];
        
        using (var file = CurioFile.Open(DbFileName))
        {
            var page = file.Append();

            page.WriteDataTo(newData.CopyTo);
            
            file.Write(page);
            file.Flush();    
        }
        
        using (var file = CurioFile.Open(DbFileName))
        {
            var page = file.Read(0);
            
            var payload = page.Payload().Span[..4];
            Assert.That(newData.SequenceEqual(payload), Is.True);
        }
    }

    [Test]
    public void RejectsInvalidMagic()
    {
        // First create a valid page,
        SetupFile();

        // then change only the magic bytes on disk.
        Twiddle(0, 0x01);
        
        // Reading that page should throw CurioException without changing length.
        using var file = CurioFile.Open(DbFileName);
        var ex = Assert.Throws<CurioException>(() =>
        {
            file.Read(0);
        });
        Assert.That(ex.Message, Is.EqualTo("Bad Magic"));
        Assert.That(new FileInfo(DbFileName).Length, Is.EqualTo(CurioPage.PageSize));
    }
    
    [Test]
    public void RejectsUnsupportedVersion()
    {
        // First create a valid page,
        SetupFile();

        // then change only the magic bytes on disk.
        Twiddle(4, 0x09);
        
        // Reading that page should throw CurioException without changing length.
        using var file = CurioFile.Open(DbFileName);
        var ex = Assert.Throws<CurioException>(() =>
        {
            file.Read(0);
        });
        Assert.That(ex.Message, Is.EqualTo("Unknown Format Version"));
        Assert.That(new FileInfo(DbFileName).Length, Is.EqualTo(CurioPage.PageSize));
    }
    
    [Test]
    public void RejectsUnknownPageKind()
    {
        SetupFile();
        Twiddle(6, 0x05);
        using var file = CurioFile.Open(DbFileName);
        var ex = Assert.Throws<CurioException>(() =>
        {
            file.Read(0);
        });
        Assert.That(ex.Message, Is.EqualTo("Unknown Page Kind"));
        Assert.That(new FileInfo(DbFileName).Length, Is.EqualTo(CurioPage.PageSize));
    }

    [Test]
    public void RejectsNonZeroReservedByte()
    {
        SetupFile();
        Twiddle(7, 0x05);
        using var file = CurioFile.Open(DbFileName);
        var ex = Assert.Throws<CurioException>(() =>
        {
            file.Read(0);
        });
        Assert.That(ex.Message, Is.EqualTo("Unknown Reserved Byte"));
        Assert.That(new FileInfo(DbFileName).Length, Is.EqualTo(CurioPage.PageSize));
    }
    
    [Test]
    public void RejectsMismatchedStoredPageNumber()
    {
        SetupFile();
        Twiddle(8, 0x05);
        using var file = CurioFile.Open(DbFileName);
        var ex = Assert.Throws<CurioException>(() =>
        {
            file.Read(0);
        });
        Assert.That(ex.Message, Is.EqualTo("Invalid Page Number"));
        Assert.That(new FileInfo(DbFileName).Length, Is.EqualTo(CurioPage.PageSize));
    }
    
    void SetupFile()
    {
        using var file = CurioFile.Open(DbFileName);
        var page = file.Append();
        file.Write(page);
        file.Flush();
    }
    
    void Twiddle(int offset, byte newByte)
    {
        using var fs = File.Open(DbFileName, FileMode.Open);
        fs.Position = offset;
        fs.WriteByte(newByte);
        fs.Flush();
    }

  

    [Test]
    public async Task AsyncReadAndWriteUseSamePageFormat()
    {
        byte[] newData = [1, 3, 3, 7];
        
        using (var file = await CurioFile.OpenAsync(DbFileName))
        {
            var page = await file.AppendAsync();

            page.WriteDataTo(newData.CopyTo);
            
            await file.WriteAsync(page);
            await file.FlushAsync();    
        }
        
        using (var file = await CurioFile.OpenAsync(DbFileName))
        {
            var page = await file.ReadAsync(0);
            
            var payload = page.Payload().Span[..4];
            Assert.That(newData.SequenceEqual(payload), Is.True);
        }
    }
}