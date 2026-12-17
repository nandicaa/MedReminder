namespace MedReminder.UI.Services;

public sealed record Toast(long Id, string Message, bool Warn);

/// <summary>Pesan singkat di pojok layar (maksimal 2 sekaligus).</summary>
public sealed class Toasts
{
    private long _next;
    private readonly List<Toast> _items = [];
    public IReadOnlyList<Toast> Items { get { lock (_items) return [.. _items]; } }
    public event Action? Changed;

    public void Show(string message, bool warn = false)
    {
        var t = new Toast(Interlocked.Increment(ref _next), message, warn);
        lock (_items)
        {
            _items.Add(t);
            while (_items.Count > 2) _items.RemoveAt(0);
        }
        Changed?.Invoke();
        _ = Task.Delay(warn ? 7000 : 4500).ContinueWith(_ =>
        {
            lock (_items) _items.Remove(t);
            Changed?.Invoke();
        }, TaskScheduler.Default);
    }
}
