using ACL_SIM_2.Models;

namespace ACL_SIM_2.Tests;

public class RampedLevelTests
{
    private static RampedLevel Make(double level = 0.0) => new(level, (from, to) => Math.Abs(to - from) * 1000);

    [Fact]
    public void MovesLinearlyToTheTarget_AndStaysThere()
    {
        var r = Make();
        Assert.Equal(1000, r.Set(1.0, 5000));
        Assert.Equal(1.0, r.Target);
        Assert.Equal(0.0, r.At(5000), 9);
        Assert.Equal(0.0, r.At(4000), 9);
        Assert.Equal(0.25, r.At(5250), 9);
        Assert.False(r.Done(5999));
        Assert.True(r.Done(6000));
        Assert.Equal(1.0, r.At(60_000));
    }

    [Fact]
    public void SameTarget_DoesNotRestart()
    {
        var r = Make();
        r.Set(1.0, 0);
        Assert.Equal(0, r.Set(1.0, 500));
        Assert.Equal(1.0, r.At(1000));
    }

    [Fact]
    public void NewTargetMidway_StartsFromTheLevelReached()
    {
        var r = Make();
        r.Set(1.0, 0);
        Assert.Equal(500, r.Set(0.0, 500));
        Assert.Equal(0.5, r.At(500), 9);
        Assert.Equal(0.25, r.At(750), 9);
        Assert.Equal(0.0, r.At(1000));
    }

    [Fact]
    public void Jump_IsThereAtOnce()
    {
        var r = Make(1.0);
        r.Set(0.0, 0);
        r.Jump(0.7);
        Assert.Equal(0.7, r.At(1));
        Assert.True(r.Done(1));
    }

    [Fact]
    public void ReachesTheTargetExactly_WhateverTheRounding()
    {
        for (var i = 0; i <= 100; i++)
        for (var j = 0; j <= 100; j++)
        {
            var r = Make(i / 97.0);
            r.Set(j / 89.0, 0);
            Assert.True(r.Done(10_000));
        }
    }
}
