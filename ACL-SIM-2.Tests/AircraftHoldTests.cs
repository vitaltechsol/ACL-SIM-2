using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Holding the aircraft in MSFS for centering. A connection closed meanwhile (app closed, Disconnect, restart for another
/// simulator) dropped the release, and the aircraft stayed frozen in MSFS: the hold knows what is still owed.
/// </summary>
public class AircraftHoldTests
{
    private readonly AircraftHold _hold = new();

    [Fact]
    public void FreezesAndUnfreezes()
    {
        Assert.False(_hold.IsFrozen);
        Assert.Equal([HoldAction.Freeze], _hold.Hold(paused: false, unpause: true));
        Assert.True(_hold.IsFrozen);
        Assert.Equal([HoldAction.Unfreeze], _hold.Release());
        Assert.False(_hold.IsFrozen);
    }

    [Fact]
    public void APausedMsfs_IsUnpausedFirst_AndPausedAgainAtTheEnd()
    {
        Assert.Equal([HoldAction.Unpause, HoldAction.Freeze], _hold.Hold(paused: true, unpause: true));
        Assert.Equal([HoldAction.Unfreeze, HoldAction.Pause], _hold.Release());
    }

    [Fact]
    public void APausedMsfs_WithNothingToRead_StaysPaused()
    {
        Assert.Equal([HoldAction.Freeze], _hold.Hold(paused: true, unpause: false));
        Assert.Equal([HoldAction.Unfreeze], _hold.Release());
    }

    [Fact]
    public void ANestedHold_KeepsWhatTheFirstOneOwes()
    {
        _hold.Hold(paused: true, unpause: true);
        _hold.Hold(paused: false, unpause: true); // unpaused by the first
        Assert.Equal([HoldAction.Unfreeze, HoldAction.Pause], _hold.Release());
    }

    [Fact]
    public void ReleasedOnlyOnce()
    {
        // Before the connection closes, and again by the centering that ends afterwards.
        _hold.Hold(paused: true, unpause: true);
        _hold.Release();
        Assert.Empty(_hold.Release());
    }

    [Fact]
    public void AfterALostConnection_TheNextOneUnfreezes_WithoutPausing()
    {
        _hold.Hold(paused: true, unpause: true);
        Assert.Equal([HoldAction.Unfreeze], _hold.Connected());
        Assert.Empty(_hold.Connected());
    }

    [Fact]
    public void AfterMsfsClosed_NothingIsOwed()
    {
        _hold.Hold(paused: true, unpause: true);
        _hold.SimulatorClosed();
        Assert.False(_hold.IsFrozen);
        Assert.Empty(_hold.Connected());
    }
}
