namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>The last lines of the log, newest first, as one text (the main window's log). Any thread.</summary>
internal sealed class RecentLines(int capacity)
{
    private readonly LinkedList<string> _lines = new();
    private readonly Lock _lock = new();

    public void Add(string line)
    {
        lock (_lock)
        {
            _lines.AddFirst(line);
            if (_lines.Count > capacity) _lines.RemoveLast();
        }
    }

    public void Clear()
    {
        lock (_lock) _lines.Clear();
    }

    public string Text
    {
        get { lock (_lock) return string.Join(Environment.NewLine, _lines); }
    }
}
