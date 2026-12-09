using System.Windows;
using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.ViewModels
{
    // What AxisManager reports for the UI (IAxisObserver). Called from any thread: everything goes to the UI thread with
    // BeginInvoke, so the encoder thread, the trim loop and the ProSim SDK thread never wait for the UI. Without a WPF
    // application (tests) nothing is shown.
    public partial class AxisViewModel : IAxisObserver
    {
        void IAxisObserver.EncoderReading(int position, double appliedTorque) => OnUi(() =>
        {
            try
            {
                EncoderPosition = position; // updates the axis model and the position bindings
                if (!double.IsNaN(appliedTorque)) CurrentTorque = appliedTorque;
            }
            catch
            {
                // Display only; one reading every 10 ms.
            }
        });

        void IAxisObserver.TorqueChanged(double appliedTorque) => OnUi(() =>
        {
            _axis.RecalculateTorqueTarget();
            if (!double.IsNaN(appliedTorque)) CurrentTorque = appliedTorque;
            NotifyPropertyChanged(nameof(AirspeedAdditionalTorqueAppliedPercent));
            NotifyPropertyChanged(nameof(Torque));
            NotifyPropertyChanged(nameof(TorqueNormalized));
            NotifyPropertyChanged(nameof(IsActive));
        });

        void IAxisObserver.StateChanged(AxisStateChange change) => OnUi(() =>
        {
            switch (change)
            {
                case AxisStateChange.CenterOffset:
                    NotifyPropertyChanged(nameof(EncoderPosition));
                    NotifyPropertyChanged(nameof(EncoderNormalized));
                    NotifyPropertyChanged(nameof(EncoderPercentage));
                    NotifyPropertyChanged(nameof(Torque));
                    NotifyPropertyChanged(nameof(TorqueNormalized));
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
            }
        });

        private static void OnUi(Action action)
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(action);
            }
            catch
            {
                // The application is shutting down.
            }
        }
    }
}
