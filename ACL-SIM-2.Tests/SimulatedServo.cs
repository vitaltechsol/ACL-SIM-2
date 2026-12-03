using ACL_SIM_2.Services;

namespace ACL_SIM_2.Tests;

/// <summary>
/// Deterministic model of an AASD drive in internal position mode, driven by simulated time.
/// <list type="bullet">
/// <item><b>Command</b> moves toward the last relative move target at <see cref="CommandSpeedUnitsPerMs"/>.
///       A new move replaces the in-flight one (target = current command + units). Stop abandons it.</item>
/// <item><b>Feedback</b> follows the command (position loop) unless a hand holds the control.</item>
/// </list>
/// Time only advances through <see cref="Delay"/> / <see cref="Advance"/>, so tests are fast and repeatable.
/// </summary>
internal sealed class SimulatedServo : IServoAxis
{
    private readonly object _sync = new();
    private double _moveTarget = double.NaN;

    public double Command { get; set; }
    public double Feedback { get; set; }
    public long NowMs { get; private set; }

    public double CommandSpeedUnitsPerMs { get; set; } = 20;
    /// <summary>Fraction of the remaining deviation the feedback closes per ms when free.</summary>
    public double FollowPerMs { get; set; } = 0.05;

    /// <summary>When set, the pilot's hand pins the control at this feedback position.</summary>
    public double? HandHoldsAt { get; set; }
    /// <summary>Simulated time at which the hand lets go.</summary>
    public long HandReleaseAtMs { get; set; } = long.MaxValue;
    /// <summary>While held, the hand keeps dragging the control at this rate (units/ms).</summary>
    public double HandVelocityUnitsPerMs { get; set; }

    /// <summary>Simulated time of the first relative move, or null if none was issued.</summary>
    public long? FirstMoveAtMs { get; private set; }

    public bool IsAvailable { get; set; } = true;
    public bool ThrowOnRead { get; set; }

    public List<string> Calls { get; } = new();

    public ServoPositionSnapshot ReadPosition()
    {
        lock (_sync)
        {
            if (ThrowOnRead) throw new InvalidOperationException("Modbus read failed");
            Calls.Add("Read");
            return new ServoPositionSnapshot(Feedback, Command - Feedback);
        }
    }

    public void MoveRelative(int encoderUnits, int rpm)
    {
        lock (_sync)
        {
            Calls.Add($"Move {encoderUnits}");
            FirstMoveAtMs ??= NowMs;
            _moveTarget = Command + encoderUnits;
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            Calls.Add("Stop");
            _moveTarget = double.NaN;
        }
    }

    public Task Delay(int ms, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Advance(ms);
        return Task.CompletedTask;
    }

    public void Advance(int ms)
    {
        lock (_sync)
        {
            for (var i = 0; i < ms; i++)
            {
                NowMs++;

                if (!double.IsNaN(_moveTarget))
                {
                    var remaining = _moveTarget - Command;
                    if (Math.Abs(remaining) <= CommandSpeedUnitsPerMs) { Command = _moveTarget; _moveTarget = double.NaN; }
                    else Command += Math.Sign(remaining) * CommandSpeedUnitsPerMs;
                }

                if (HandHoldsAt.HasValue && NowMs >= HandReleaseAtMs)
                    HandHoldsAt = null;

                if (HandHoldsAt.HasValue)
                {
                    HandHoldsAt += HandVelocityUnitsPerMs;
                    Feedback = HandHoldsAt.Value;
                }
                else
                {
                    Feedback += (Command - Feedback) * FollowPerMs;
                    if (Math.Abs(Command - Feedback) < 0.5) Feedback = Command;
                }
            }
        }
    }

    public int CountMoves() { lock (_sync) return Calls.Count(c => c.StartsWith("Move")); }
}
