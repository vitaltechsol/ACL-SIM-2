using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Views.Controls;

/// <summary>
/// A calibration lamp in the setup window: an icon and a label, coloured by <see cref="State"/>
/// (<see cref="CalibrationLamp"/>); <see cref="Caution"/> lamps (hands off) warn in amber and red.
/// </summary>
public partial class StepLamp : UserControl
{
    public StepLamp() => InitializeComponent();

    public static readonly DependencyProperty StateProperty =
        DependencyProperty.Register(nameof(State), typeof(CalibrationLamp), typeof(StepLamp), new PropertyMetadata(CalibrationLamp.Off));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(StepLamp), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(StepLamp), new PropertyMetadata(null));

    public static readonly DependencyProperty CautionProperty =
        DependencyProperty.Register(nameof(Caution), typeof(bool), typeof(StepLamp), new PropertyMetadata(false));

    public CalibrationLamp State
    {
        get => (CalibrationLamp)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>A 24 x 24 geometry (theme: ArrowLeftGeometry, CenterGeometry, HandGeometry, ...).</summary>
    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool Caution
    {
        get => (bool)GetValue(CautionProperty);
        set => SetValue(CautionProperty, value);
    }
}
