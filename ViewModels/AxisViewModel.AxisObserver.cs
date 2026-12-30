using System.Windows;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.ViewModels;

// What AxisManager reports for the UI (IAxisObserver). Called from any thread: everything goes to the UI thread with
// BeginInvoke, so the encoder thread, the trim loop and the ProSim SDK thread never wait for the UI. Without a WPF
// application (tests) nothing is shown.
public partial class AxisViewModel : IAxisObserver
{
    // The latest encoder reading, shown by one refresh however many arrive before the UI gets to it.
    private readonly CoalescedRefresh _readingRefresh;
    private readonly Lock _readingLock = new();
    private (int Position, double AppliedTorque) _reading;

    void IAxisObserver.EncoderReading(int position, double appliedTorque)
    {
        lock (_readingLock) _reading = (position, appliedTorque);
        _readingRefresh.Request();
    }

    private void ShowLatestReading()
    {
        (int Position, double AppliedTorque) reading;
        lock (_readingLock) reading = _reading;
        try
        {
            EncoderPosition = reading.Position; // updates the axis model and the position bindings
            if (!double.IsNaN(reading.AppliedTorque)) CurrentTorque = reading.AppliedTorque;
        }
        catch
        {
            // Display only; one reading every 10 ms.
        }
    }

    void IAxisObserver.TorqueChanged(double appliedTorque) => OnUi(() =>
    {
        _axis.RecalculateTorqueTarget();
        if (!double.IsNaN(appliedTorque)) CurrentTorque = appliedTorque;
        NotifyPropertyChanged(nameof(AirspeedAdditionalTorqueAppliedPercent));
        NotifyPropertyChanged(nameof(AirspeedIas));
    });

    void IAxisObserver.StateChanged(AxisStateChange change) => OnUi(() =>
    {
        switch (change)
        {
            case AxisStateChange.CenterOffset:
                NotifyPropertyChanged(nameof(EncoderPosition));
                NotifyPropertyChanged(nameof(EncoderNormalized));
                NotifyPropertyChanged(nameof(EncoderPercentage));
                break;
            case AxisStateChange.Autopilot:
                NotifyPropertyChanged(nameof(AutopilotOn));
                NotifyPropertyChanged(nameof(MotorIsMoving));
                break;
            case AxisStateChange.MotorIsMoving:
                NotifyPropertyChanged(nameof(MotorIsMoving));
                break;
            case AxisStateChange.Hydraulics:
                NotifyPropertyChanged(nameof(HydraulicsOn));
                break;
            case AxisStateChange.Centered:
                NotifyCenteringStatus();
                break;
        }
    });

    /// <summary>Queues <paramref name="action"/> on the UI thread; false when there is none.</summary>
    private static bool OnUi(Action action)
    {
        try
        {
            if (Application.Current?.Dispatcher is not { } dispatcher) return false;
            dispatcher.BeginInvoke(action);
            return true;
        }
        catch
        {
            // The application is shutting down.
            return false;
        }
    }
}
