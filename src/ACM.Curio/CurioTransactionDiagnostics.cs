namespace ACM.Curio;

/// <summary>Internal persistence-boundary observer for deterministic exception/exit tests, never a user-controlled fault flag.</summary>
internal static class CurioTransactionDiagnostics
{
    static readonly AsyncLocal<Action<string, string?>?> Current = new();
    internal static Action<string, string?>? Observer { get => Current.Value; set => Current.Value = value; }
    internal static void Reached(string point, string? target = null) => Observer?.Invoke(point, target);
}
