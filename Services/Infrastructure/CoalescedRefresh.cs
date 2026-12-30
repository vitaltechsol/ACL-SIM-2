namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>
/// Runs a refresh on another thread (the UI's), at most one waiting at a time: requests made before it runs are the same
/// one. For values that change faster than they are worth showing: the refresh reads the latest, and a busy UI does not
/// collect a queue of old ones.
/// </summary>
/// <param name="post">Queues the action on the other thread, or runs it at once; false when it could do neither.</param>
/// <param name="refresh">Shows the latest value, on that thread.</param>
internal sealed class CoalescedRefresh(Func<Action, bool> post, Action refresh)
{
    private int _waiting;

    /// <summary>A value to show was stored. Any thread; never waits for the refresh.</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref _waiting, 1) == 1) return;
        if (!post(Run)) Interlocked.Exchange(ref _waiting, 0);
    }

    private void Run()
    {
        // Before the refresh reads the value: one stored from here on asks for another refresh.
        Interlocked.Exchange(ref _waiting, 0);
        refresh();
    }
}
