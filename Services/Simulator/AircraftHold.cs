namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// What <see cref="MsfsPmdgManager"/> sends MSFS to hold the aircraft for centering, and what it still owes: a frozen
/// aircraft stays frozen in MSFS when the app disconnects, so it is unfrozen before a connection is closed, and at the next
/// connection when this one was lost. No SimConnect here (unit tested). Used from the connection's thread; an abandoned
/// connection attempt can end while the next one runs, hence the lock.
/// </summary>
internal sealed class AircraftHold
{
    private readonly Lock _lock = new();
    private bool _frozen;
    private bool _pauseAgain; // MSFS was paused, and unpaused for the centering

    /// <summary>The aircraft is frozen by this app (or was asked to be): <see cref="Release"/> is owed.</summary>
    public bool IsFrozen { get { lock (_lock) return _frozen; } }

    /// <summary>Freezes the aircraft; with <paramref name="unpause"/>, a paused MSFS is unpaused first.</summary>
    public IReadOnlyList<HoldAction> Hold(bool paused, bool unpause)
    {
        lock (_lock)
        {
            _frozen = true;
            if (!paused || !unpause) return [HoldAction.Freeze];
            _pauseAgain = true;
            return [HoldAction.Unpause, HoldAction.Freeze];
        }
    }

    /// <summary>Unfreezes the aircraft and pauses MSFS again if the hold unpaused it. Nothing when it is not held.</summary>
    public IReadOnlyList<HoldAction> Release()
    {
        lock (_lock)
        {
            if (!_frozen) return [];
            var pauseAgain = _pauseAgain;
            _frozen = _pauseAgain = false;
            return pauseAgain ? [HoldAction.Unfreeze, HoldAction.Pause] : [HoldAction.Unfreeze];
        }
    }

    /// <summary>A new connection: the aircraft the lost one left frozen is unfrozen (not paused again: too long ago).</summary>
    public IReadOnlyList<HoldAction> Connected()
    {
        lock (_lock) _pauseAgain = false;
        return Release();
    }

    /// <summary>MSFS closed: nothing is frozen any more.</summary>
    public void SimulatorClosed()
    {
        lock (_lock) _frozen = _pauseAgain = false;
    }
}
