using System.ComponentModel;
using System.Windows.Media;
using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Infrastructure;

namespace ACL_SIM_2.ViewModels;

public partial class AxisViewModel : INotifyPropertyChanged
{
    public enum EncoderConnectionState
    {
        NotConfigured,
        Connected,
        Failed
    }

    private readonly Axis _axis;
    private EncoderConnectionState _connectionState = EncoderConnectionState.NotConfigured;

    public AxisViewModel(Axis axis)
    {
        _axis = axis;
        _enabled = _axis.Settings.Enabled; // from the saved settings
        _readingRefresh = new CoalescedRefresh(OnUi, ShowLatestReading);

        if (!string.IsNullOrWhiteSpace(_axis.Settings.RS485Ip))
            _connectionState = EncoderConnectionState.Failed; // updated once the encoder connects
    }

    public string Name => _axis.Name;

    public EncoderConnectionState ConnectionState
    {
        get => _connectionState;
        set
        {
            if (_connectionState == value) return;
            _connectionState = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConnectionState)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConnectionBrush)));
        }
    }

    // UI-friendly brush for binding to an Ellipse.Fill
    public Brush ConnectionBrush
    {
        get
        {
            return _connectionState switch
            {
                EncoderConnectionState.Connected => Brushes.Green,
                EncoderConnectionState.Failed => Brushes.Red,
                _ => Brushes.Gray,
            };
        }
    }

    public double EncoderPosition
    {
        get => _axis.EncoderPosition;
        set
        {
            if (_axis.EncoderPosition == value) return;
            _axis.UpdateFromEncoder(value);
            // Up to 100 times a second: only what the position changes. The status flags are notified where they change
            // (IAxisObserver.StateChanged, or NotifyPropertyChanged by who sets them).
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EncoderPosition)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EncoderNormalized)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EncoderPercentage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AirspeedAdditionalTorqueAppliedPercent)));
        }
    }

    private double _currentTorque;
    /// <summary>
    /// Current torque value managed by AxisManager (calculated from encoder position).
    /// </summary>
    public double CurrentTorque
    {
        get => _currentTorque;
        set
        {
            if (Math.Abs(_currentTorque - value) < 1e-6) return;
            _currentTorque = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentTorque)));
        }
    }

    /// <summary>
    /// Encoder position as percentage from center (0-100%), using direction-aware normalization.
    /// </summary>
    public double EncoderPercentage
    {
        get
        {
            // Relative position: 0 at center, negative=left, positive=right
            var relativePos = _axis.EncoderPosition - _axis.EncoderCenterOffset;

            double normalizedDistance;
            if (relativePos >= 0)
            {
                normalizedDistance = System.Math.Min(1.0, relativePos / System.Math.Max(1e-6, _axis.Settings.FullRightPosition));
            }
            else
            {
                normalizedDistance = System.Math.Min(1.0, System.Math.Abs(relativePos) / System.Math.Max(1e-6, System.Math.Abs(_axis.Settings.FullLeftPosition)));
            }

            return normalizedDistance * 100.0; // Convert to percentage
        }
    }

    // UI-friendly status properties
    public bool IsReversed => _axis.Settings.ReversedMotor;

    /// <summary>The axis sends its own position to the simulator (main window marker; Center Controls uses its left hard stop).</summary>
    public bool SendsPositionToSimulator => _axis.Settings.SendPositionToSimulator;

    public bool HydraulicsOn => _axis.HydraulicsOn;

    public bool AutopilotOn => _axis.AutopilotOn;

    public bool MotorIsMoving => _axis.MotorIsMoving;

    public double AirspeedAdditionalTorqueAppliedPercent => _axis.AirspeedAdditionalTorqueAppliedPercent;

    /// <summary>Airspeed received from the simulator (knots; 0 until it sends one), shown next to the torque it adds.</summary>
    public double AirspeedIas => _axis.AirspeedIas;

    private bool _isCentering;
    public bool IsCentering
    {
        get => _isCentering;
        set
        {
            if (_isCentering == value) return;
            _isCentering = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCentering)));
            NotifyCenteringStatus();
        }
    }

    /// <summary>
    /// Cancels the motor steps after calibration Done, null when they do not run (UI thread). They go on when the setup
    /// window closes, so the main window's Cancel must reach them (<see cref="CancelCenteringRun"/>).
    /// </summary>
    public CancellationTokenSource? CenteringRun { get; set; }

    /// <summary>Stops <see cref="CenteringRun"/>; false when there is none. <see cref="IsCentering"/> ends once the motor has stopped.</summary>
    public bool CancelCenteringRun()
    {
        if (CenteringRun is not { } run) return false;
        run.Cancel();
        return true;
    }

    /// <summary>
    /// The setup window loads the saved settings into the axis: not while the motor moves it (the moving torque search
    /// changes Moving Torque as it goes, and the saved value came in as one step).
    /// </summary>
    public bool CanOpenSetup => !IsCentering;

    /// <summary>
    /// The main window flags the axis (enabled, not centering now) until a centering has found its center: trim and the
    /// return to trim do not run before, and the position sent to the simulator (only after a failed centering) may be off.
    /// </summary>
    public bool NeedsCentering => Enabled && !IsCentering && !_axis.Centered;

    /// <summary>Not calibrated (Center All skips it): the flag says so instead of "not centered".</summary>
    private bool NeedsCalibration => _axis.Settings.CenteringBlockedReason() != null;

    public string CenteringStatusText => NeedsCalibration ? "NOT CALIBRATED" : "NOT CENTERED";

    public string CenteringStatusTip => NeedsCalibration
        ? "Center All skips this axis until it is calibrated: open Setup and click Calibrate."
        : "Click Center All. Until the axis is centered, trim and the return to trim after the autopilot do not work, and the position sent to the simulator may be off.";

    /// <summary>The centered or calibrated state may have changed (centering, calibration, settings).</summary>
    public void NotifyCenteringStatus()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NeedsCentering)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CenteringStatusText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CenteringStatusTip)));
    }

    // Normalized values for UI (0..1)
    public double EncoderNormalized
    {
        get
        {
            // Map encoder to 0-1 range using relative full left/right positions
            var relativePos = _axis.EncoderPosition - _axis.EncoderCenterOffset;
            var range = System.Math.Max(1e-6, _axis.Settings.FullRightPosition - _axis.Settings.FullLeftPosition);
            var normalized = (relativePos - _axis.Settings.FullLeftPosition) / range;
            return System.Math.Max(0.0, System.Math.Min(1.0, normalized)); // clamp to 0-1
        }
    }

    public Axis Underlying => _axis;

    /// <summary>
    /// Notify UI that a property has changed. For internal use and by related ViewModels.
    /// </summary>
    public void NotifyPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}