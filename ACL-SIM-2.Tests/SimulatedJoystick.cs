namespace ACL_SIM_2.Tests;

/// <summary>
/// Simulates the ProSim axis reading (0..1024, 512 = center) produced by the yoke's joystick sensor,
/// driven by the simulated motor position:
/// <list type="bullet">
/// <item><b>Backlash</b>: the sensor shaft only moves once the motor has taken up the slack.</item>
/// <item><b>Latency</b>: ProSim reports the sensor position from <see cref="LatencyMs"/> ago.</item>
/// <item><b>Noise</b> and integer <b>quantization</b>, and clamping at the rails (dead zone at the ends).</item>
/// </list>
/// The true center is the motor feedback position at which a slack-free sensor reads exactly 512.
/// </summary>
internal sealed class SimulatedJoystick
{
    private readonly SimulatedServo _servo;
    private readonly Queue<double> _history = new();
    private readonly Random _rng;
    private double _shaft;

    public SimulatedJoystick(SimulatedServo servo, double trueCenter, double trueGain, int seed = 42)
    {
        _servo = servo;
        TrueCenter = trueCenter;
        TrueGain = trueGain;
        _rng = new Random(seed);
        _shaft = servo.Feedback;
        servo.OnTick = Tick;
    }

    /// <summary>Feedback position where ProSim reads 512.</summary>
    public double TrueCenter { get; }
    /// <summary>Encoder units per ProSim unit (signed).</summary>
    public double TrueGain { get; }

    public int LatencyMs { get; init; }
    /// <summary>Total slack in encoder units (the shaft lags the motor by up to half of this either way).</summary>
    public double BacklashUnits { get; init; }
    /// <summary>Peak uniform noise in ProSim units.</summary>
    public double NoiseProSim { get; init; }
    public bool Quantize { get; init; } = true;
    /// <summary>ProSim stays clamped while the motor is more than this many ProSim units from center (simulated dead zone).</summary>
    public double RailBeyondProSim { get; init; } = 512;
    /// <summary>What ProSim reads while clamped at the low / high rail (real axes read e.g. 25 or 43, not 0).</summary>
    public double RailLowReads { get; init; }
    public double RailHighReads { get; init; } = 1024;

    /// <summary>Lowest / highest true (unclamped, slack-free) ProSim position the control reached so far.</summary>
    public double MinTrueProSim { get; private set; } = double.PositiveInfinity;
    public double MaxTrueProSim { get; private set; } = double.NegativeInfinity;

    private void Tick()
    {
        var half = BacklashUnits / 2;
        var fb = _servo.Feedback;
        if (fb > _shaft + half) _shaft = fb - half;
        else if (fb < _shaft - half) _shaft = fb + half;

        var trueP = 512 + (fb - TrueCenter) / TrueGain;
        MinTrueProSim = Math.Min(MinTrueProSim, trueP);
        MaxTrueProSim = Math.Max(MaxTrueProSim, trueP);

        _history.Enqueue(_shaft);
        while (_history.Count > LatencyMs + 1) _history.Dequeue();
    }

    public double Read()
    {
        var shaft = _history.Count > LatencyMs ? _history.Peek() : _shaft;
        var p = 512 + (shaft - TrueCenter) / TrueGain;
        if (Math.Abs(p - 512) > RailBeyondProSim) p = p > 512 ? RailHighReads : RailLowReads;
        p += (_rng.NextDouble() * 2 - 1) * NoiseProSim;
        if (Quantize) p = Math.Round(p);
        return Math.Clamp(p, 0, 1024);
    }
}
