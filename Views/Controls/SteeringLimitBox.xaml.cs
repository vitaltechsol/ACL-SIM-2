using System.Windows.Controls;
using System.Windows.Input;

namespace ACL_SIM_2.Views.Controls;

/// <summary>
/// "Limit max angle" on the Rudder and Tiller cards: the switch, the angle and the nose wheel's angle below. Its
/// DataContext is a <see cref="ViewModels.SteeringLimitViewModel"/>.
/// </summary>
public partial class SteeringLimitBox : UserControl
{
    public SteeringLimitBox() => InitializeComponent();

    /// <summary>Enter applies the angle (leaving the box does too).</summary>
    private void AngleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        box.SelectAll();
        e.Handled = true;
    }
}
