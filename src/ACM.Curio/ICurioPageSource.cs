namespace ACM.Curio;

public interface ICurioPageSource
{
    string Identity { get; }
    Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default);
    Task WriteAsync(CurioPage page, CancellationToken ct = default);
    Task FlushAsync(CancellationToken ct = default);
}
