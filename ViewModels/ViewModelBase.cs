using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ACL_SIM_2.ViewModels;

/// <summary>Property change notification for view models.</summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/>; an empty name means every property.</summary>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>Sets a backing field and notifies when the value changed.</summary>
    /// <returns>True when the value changed.</returns>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>
    /// Sets a value stored elsewhere (e.g. a settings object) through <paramref name="set"/> and notifies when it
    /// changed.
    /// </summary>
    /// <returns>True when the value changed.</returns>
    protected bool SetProperty<T>(T current, T value, Action<T> set, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return false;
        set(value);
        OnPropertyChanged(propertyName);
        return true;
    }
}
