using ACL_SIM_2.Models;
using ACL_SIM_2.Services.AxisControl;
using ACL_SIM_2.ViewModels;

namespace ACL_SIM_2.Tests;

/// <summary>Which axes Center All and the auto-center on startup leave alone.</summary>
public class CenterAllRuleTests
{
    [Fact]
    public void AReadyAxis_IsCentered()
        => Assert.Null(CenterAllRule.SkipReason(busy: false, blockedReason: null, readsSimulator: true, simValueReceived: true));

    [Fact]
    public void WithoutTheSimulatorsPosition_NotCentered()
    {
        // Auto-center went on after its 30 s with every axis: this one read 0 (full deflection) and was driven to its stop.
        var reason = CenterAllRule.SkipReason(busy: false, blockedReason: null, readsSimulator: true, simValueReceived: false);
        Assert.Contains("position", reason);
    }

    [Fact]
    public void AnAxisThatSendsItsOwnPosition_NeedsNoReading()
        => Assert.Null(CenterAllRule.SkipReason(busy: false, blockedReason: null, readsSimulator: false, simValueReceived: false));

    [Fact]
    public void AnAxisTheMotorAlreadyMoves_IsLeftAlone_WhateverElse()
        => Assert.Equal(CenterAllRule.Busy, CenterAllRule.SkipReason(busy: true, blockedReason: "not calibrated", readsSimulator: true, simValueReceived: true));

    [Fact]
    public void AnUncalibratedAxis_GivesItsOwnReason()
        => Assert.Equal("not calibrated", CenterAllRule.SkipReason(busy: false, blockedReason: "not calibrated", readsSimulator: true, simValueReceived: false));

    [Fact]
    public void Setup_CannotBeOpenedWhileTheMotorMovesTheAxis()
    {
        var vm = new AxisViewModel(new Axis("Roll"));
        Assert.True(vm.CanOpenSetup);
        vm.IsCentering = true;
        Assert.False(vm.CanOpenSetup);
    }
}
