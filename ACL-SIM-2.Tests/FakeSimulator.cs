using System.Reflection;
using ACL_SIM_2.Services.Simulator;

namespace ACL_SIM_2.Tests;

/// <summary>
/// An <see cref="IAircraftManager"/> for tests: values are set by property name (<see cref="Set"/>; default until then),
/// events raised by name (<see cref="Raise{T}"/>). Methods do nothing;
/// the control positions sent are kept (<see cref="SentInputs"/>).
/// </summary>
public class FakeSimulator : DispatchProxy
{
    private readonly Dictionary<string, object> _values = new();
    private readonly Dictionary<string, Delegate?> _events = new();

    /// <summary>Every <see cref="IAircraftManager.SendControlInput"/>.</summary>
    public List<(ControlInput Input, double Value)> SentInputs { get; } = new();

    public static (IAircraftManager Simulator, FakeSimulator Control) Create()
    {
        var simulator = Create<IAircraftManager, FakeSimulator>();
        return (simulator, (FakeSimulator)(object)simulator);
    }

    public void Set(string property, object value) => _values[property] = value;

    public void Raise<T>(string eventName, T args) where T : EventArgs
        => ((EventHandler<T>?)_events.GetValueOrDefault(eventName))?.Invoke(this, args);

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var name = method!.Name;
        if (name == nameof(IAircraftManager.SendControlInput))
            SentInputs.Add(((ControlInput)args![0]!, (double)args[1]!));
        else if (name.StartsWith("add_"))
            _events[name[4..]] = Delegate.Combine(_events.GetValueOrDefault(name[4..]), (Delegate?)args![0]);
        else if (name.StartsWith("remove_"))
            _events[name[7..]] = Delegate.Remove(_events.GetValueOrDefault(name[7..]), (Delegate?)args![0]);
        else if (name.StartsWith("get_") && _values.TryGetValue(name[4..], out var value))
            return value;
        else if (method.ReturnType.IsValueType && method.ReturnType != typeof(void))
            return Activator.CreateInstance(method.ReturnType);
        return null;
    }
}
