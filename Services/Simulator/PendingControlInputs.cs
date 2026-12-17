namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// The control inputs waiting to be sent to the simulator, latest value wins (<see cref="IAircraftManager.SendControlInput"/>):
/// the encoder thread sets them at its own rate, the simulator's sender takes them when it can. A value equal to the
/// one sent or waiting is not queued again. Thread-safe.
/// </summary>
public sealed class PendingControlInputs
{
    private static readonly int Count = Enum.GetValues<ControlInput>().Length;

    private readonly Lock _lock = new();
    private readonly double[] _pending = Filled(double.NaN);
    private readonly double[] _sent = Filled(double.NaN);

    /// <summary>Queues <paramref name="value"/> for <paramref name="input"/>.</summary>
    /// <returns>True when there is something new to send (the sender should be woken).</returns>
    public bool Set(ControlInput input, double value)
    {
        if (double.IsNaN(value)) return false;
        var i = (int)input;
        lock (_lock)
        {
            var last = double.IsNaN(_pending[i]) ? _sent[i] : _pending[i];
            if (last.Equals(value)) return false;
            _pending[i] = value;
            return true;
        }
    }

    /// <summary>The values to send now (empty if none), counted as sent.</summary>
    public IReadOnlyList<(ControlInput Input, double Value)> Take()
    {
        List<(ControlInput, double)>? taken = null;
        lock (_lock)
        {
            for (var i = 0; i < Count; i++)
            {
                if (double.IsNaN(_pending[i])) continue;
                (taken ??= []).Add(((ControlInput)i, _pending[i]));
                _sent[i] = _pending[i];
                _pending[i] = double.NaN;
            }
        }
        return taken ?? (IReadOnlyList<(ControlInput, double)>)[];
    }

    /// <summary>Forgets everything (disconnected): the next value of each input is sent, whatever it is.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            Array.Fill(_pending, double.NaN);
            Array.Fill(_sent, double.NaN);
        }
    }

    private static double[] Filled(double value)
    {
        var a = new double[Count];
        Array.Fill(a, value);
        return a;
    }
}
