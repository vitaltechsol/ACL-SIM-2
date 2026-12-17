using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

public class SentRangeLogTests
{
    [Fact]
    public void LogsTheRangeAsItGrows_AtMostEveryTwoSeconds()
    {
        var r = new SentRangeLog();
        var log = new List<string>();

        r.Note(0, 512, 0, log.Add);         // first reading: nothing grown yet
        r.Note(-5000, 256, 100, log.Add);   // grown: logged
        r.Note(-10000, 0, 500, log.Add);    // grown, too soon: kept for later
        r.Note(-10000, 0, 2200, log.Add);   // 2 s after the last: the growth at 500 is logged
        r.Note(-10000, 0, 3000, log.Add);   // not grown since: nothing
        r.Note(9000, 1000, 4300, log.Add);  // grown: logged

        Assert.Equal(3, log.Count);
        Assert.Contains("256.00 .. 512.00", log[0]);
        Assert.Contains("0.00 .. 512.00", log[1]);
        Assert.Contains("0.00 .. 1000.00", log[2]);
        Assert.Contains("-10000 / +9000", log[2]);
    }

    [Fact]
    public void Reset_StartsAgain()
    {
        var r = new SentRangeLog();
        var log = new List<string>();
        r.Note(0, 512, 0, log.Add);
        r.Note(-10000, 0, 100, log.Add);
        r.Reset();
        r.Note(0, 512, 200, log.Add);
        r.Note(100, 520, 300, log.Add);

        Assert.Equal(2, log.Count);
        Assert.Contains("512.00 .. 520.00", log[1]);
    }
}
