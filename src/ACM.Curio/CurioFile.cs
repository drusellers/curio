namespace ACM.Curio;

public class CurioFile : IDisposable
{
    bool _disposed;
    readonly FileStream _stream;

    CurioFile(FileStream stream)
    {
        _disposed = false;
        _stream = stream;
    }

    public uint PageCount => (uint)_stream.Length / CurioPage.PageSize;
    public int Length => (int)_stream.Length;

    public static CurioFile Open(string path)
    {
        var fi = new FileInfo(path);
        
        CurioFileConstraints.EnsureFileExists(fi);
        CurioFileConstraints.EnsureValidFileLength(fi);

        var stream = fi.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return new CurioFile(stream);
    }
    
    public static async Task<CurioFile> OpenAsync(string path, CancellationToken ct = default)
    {
        var fi = new FileInfo(path);
        
        CurioFileConstraints.EnsureFileExists(fi);
        CurioFileConstraints.EnsureValidFileLength(fi);

        // assuming future async work on open
        await Task.Yield();
        
        var stream = fi.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return new CurioFile(stream);
    }

    public CurioPage Append()
    {
        var pageNumber = new PageNumber(PageCount);
        var buff = CurioPage.CreatePageMemory(pageNumber);
        
        var offset = CurioPage.CalculateOffset(pageNumber);
        _stream.Position = offset.Start;
        
        _stream.Write(buff.Span);
        _stream.Flush();
        
        return new CurioPage(pageNumber, buff);
    }
    
    public async Task<CurioPage> AppendAsync(CancellationToken ct = default)
    {
        var pageNumber = new PageNumber(PageCount);
        var buff = CurioPage.CreatePageMemory(pageNumber);
        
        
        var offset = CurioPage.CalculateOffset(pageNumber);
        _stream.Position = offset.Start;
        
        await _stream.WriteAsync(buff, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
        
        return new CurioPage(pageNumber, buff);
    }
    
    public CurioPage Read(PageNumber pageNumber)
    {
        CurioFileConstraints.ValidatePageNumber(this, pageNumber);

        var buffer = CurioPage.CreateEmptyPageMemory();
        // seek to the correct position
        var offset = CurioPage.CalculateOffset(pageNumber);
        _stream.Position = offset.Start;
        _stream.ReadExactly(buffer.Span);
        
        var page = new CurioPage(pageNumber, buffer);

        return page;
    }

    public async Task<CurioPage> ReadAsync(PageNumber pageNumber, CancellationToken ct = default)
    {
        CurioFileConstraints.ValidatePageNumber(this, pageNumber);

        var buffer = CurioPage.CreateEmptyPageMemory();
        // seek to the correct position
        var offset = CurioPage.CalculateOffset(pageNumber);
        _stream.Position = offset.Start;
        await _stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        
        return new CurioPage(pageNumber, buffer);
    }
    
    public void Write(CurioPage page)
    {
        CurioFileConstraints.ValidatePageSize(page);
        CurioFileConstraints.ValidatePageNumber(this, page);
        
        var offset = CurioPage.CalculateOffset(page.PageNumber);
        _stream.Position = offset.Start;
        // WriteTo vs WriteRecord or WriteData
        page.WriteTo(b =>
        {
            _stream.Write(b.Span);
        });
    }
    
    public async Task WriteAsync(CurioPage page, CancellationToken ct = default)
    {
        CurioFileConstraints.ValidatePageSize(page);
        CurioFileConstraints.ValidatePageNumber(this, page);
        
        var offset = CurioPage.CalculateOffset(page.PageNumber);
        _stream.Position = offset.Start;
        await page.WriteToAsync(async (b,c) =>
        {
                await _stream.WriteAsync(b, c).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }
    
    public void Flush()
    {
        _stream.Flush();
    }
    
    public async Task FlushAsync(CancellationToken ct = default)
    {
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }
    
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stream.Flush(); }
        finally { _stream.Dispose(); }
    }
    
    class CurioFileConstraints
    {
        public static void ValidatePageNumber(CurioFile file, CurioPage page)
        {
            if (page.PageNumber < file.PageCount) return;

            throw new CurioException("Invalid Page Number");
        }

        public static void ValidatePageNumber(CurioFile file, PageNumber pageNumber)
        {
            // since we are 0 based
            if (pageNumber >= file.PageCount )
            {
                throw new CurioException("Page number is greater than page count.");
            }
            if (pageNumber < 0 )
            {
                throw new CurioException("Page number is a negative number.");
            }
        }
        
        public static void ValidatePageSize(CurioPage page)
        {
            if (page.MemoryLength == CurioPage.PageSize) return;

            throw new CurioException("Invalid Page Size");
        }
        
        public static void EnsureFileExists(FileInfo fi)
        {
            if (fi.Exists) return;

            using var stream = fi.Create();
            stream.Flush();
        }    
        
        public static void EnsureValidFileLength(FileInfo fi)
        {
            var clean = fi.Length % CurioPage.PageSize == 0;
        
            if(!clean) throw new CurioException("CurioFileConstraints. File is not a clean number of DB pages.");
        }    
    }
}
