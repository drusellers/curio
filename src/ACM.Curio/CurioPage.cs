namespace ACM.Curio;

public class CurioPage
{
    public const int PageSize = 4096;

    readonly Memory<byte> _pageData;
    
    public CurioPage(PageNumber pageNumber, Memory<byte> buff)
    {
        if (buff.Length != PageSize)
        {
            throw new CurioException("Bad Buffer");
        }
        
        PageNumber = pageNumber;
        _pageData = buff;
        
        var b = _pageData[..CurioPageHeader.Length];
        Header = CurioPageHeader.From(pageNumber, b.Span);
        SlotMeta = CurioSlotMetadata.From(_pageData.Slice(CurioPageHeader.Length, CurioSlotMetadata.Length));
    }
    
    public PageNumber PageNumber { get; }
    
    public CurioPageHeader Header { get; }
    public CurioSlotMetadata SlotMeta { get; set; }
    

    public static Offset CalculateOffset(uint pageNumber)
    {
        return new (PageSize * pageNumber, PageSize * (pageNumber + 1), PageSize);
    }
    
    public static Offset CalculateOffset(PageNumber pageNumber)
    {
        return CalculateOffset((uint)pageNumber) ;
    }


    public static Memory<byte> CreatePageMemory(PageNumber pageNumber)
    {
        var header = new CurioPageHeader
        {
            PageNumber = pageNumber
        };
        var mem = new Memory<byte>(new byte[PageSize]);
        header.CopyTo(mem.Span);
        return mem;
    }
    
    public static Memory<byte> CreateEmptyPageMemory()
    {
        return new Memory<byte>(new byte[PageSize]);
    }

    public ReadOnlyMemory<byte> Payload()
    {
        return _pageData[CurioPageHeader.Length..];
    }

    public void WriteDataTo(Action<Memory<byte>> action)
    {
        var x = _pageData[CurioPageHeader.Length..];
        action(x);
    }
    public async Task WriteDataToAsync(Func<Memory<byte>, CancellationToken, Task> action, CancellationToken ct = default)
    {
        var x = _pageData[CurioPageHeader.Length..];
        await action(x, ct);
    }
    
    public CurioSlotEntry WriteSlot(byte[] data)
    {
        if (data.Length > ushort.MaxValue)
        {
            throw new CurioException("Slot Data too big");
        }
        var length = (ushort)data.Length;
        
        var entry = SlotMeta.AddSlot(length);

        WriteDataToSlotBuff(entry, data);
        
        return entry;
    }
    
    public async Task<CurioSlotEntry> WriteSlotAsync(byte[] data)
    {
        await Task.Yield();

        return WriteSlot(data);
    }

    void WriteDataToSlotBuff(CurioSlotEntry entry, byte[] data)
    {
        var memory = _pageData.Slice(entry.RecordStartOffset, entry.RecordLength);
        data.CopyTo(memory);
    }
    
    internal void WriteTo(Action<Memory<byte>> action)
    {
        // write header
        // write slot meta
        
        action(_pageData);
    }
    
    internal async Task WriteToAsync(Func<Memory<byte>, CancellationToken, Task> action, CancellationToken ct = default)
    {
        // write header
        // write slot meta
        
        await action(_pageData, ct);
    }

    public ReadOnlyMemory<byte> ReadSlot(ushort slotIndex)
    {
        var slotEntry = SlotMeta.Entries[slotIndex];
        return _pageData.Slice(slotEntry.RecordStartOffset, slotEntry.RecordLength);
    }
    
    public async Task<ReadOnlyMemory<byte>> ReadSlotAsync(ushort slotIndex, CancellationToken ct = default)
    {
        await Task.Yield();
        
        return ReadSlot(slotIndex);
    }
    
    public int MemoryLength => _pageData.Length;
    public ReadOnlyMemory<byte> Mem => _pageData;

    
}