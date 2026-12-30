using ACL_SIM_2.Models;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Tests;

/// <summary>Encoder readings come 100 times a second per axis: they notify only what the position changes.</summary>
public class AxisViewModelNotificationTests
{
    [Fact]
    public void AReading_NotifiesThePosition_NotTheStatusFlags()
    {
        var vm = new AxisViewModel(new Axis("Pitch"));
        var notified = new List<string?>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        vm.EncoderPosition = 100;

        Assert.Equal(
        [
            nameof(vm.AirspeedAdditionalTorqueAppliedPercent), nameof(vm.EncoderNormalized),
            nameof(vm.EncoderPercentage), nameof(vm.EncoderPosition),
        ], notified.Order());

        notified.Clear();
        vm.EncoderPosition = 100; // at rest
        Assert.Empty(notified);
    }
}
