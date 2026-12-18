using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Tests;

public class SentRangeLogTests
{
    private static void Add(List<string> log, string? message)
    {
        if (message != null) log.Add(message);
    }

    [Fact]
    public void LogsTheRangeAsItGrows_AtMostEveryTwoSeconds()
    {
        var r = new SentRangeLog();
        var log = new List<string>();

        Add(log, r.Note(0, 512, 0));         // first reading: nothing grown yet
        Add(log, r.Note(-5000, 256, 100));   // grown: logged
        Add(log, r.Note(-10000, 0, 500));    // grown, too soon: kept for later
        Add(log, r.Note(-10000, 0, 2200));   // 2 s after the last: the growth at 500 is logged
        Add(log, r.Note(-10000, 0, 3000));   // not grown since: nothing
        Add(log, r.Note(9000, 1000, 4300));  // grown: logged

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
        Add(log, r.Note(0, 512, 0));
        Add(log, r.Note(-10000, 0, 100));
        r.Reset();
        Add(log, r.Note(0, 512, 200));
        Add(log, r.Note(100, 520, 300));

        Assert.Equal(2, log.Count);
        Assert.Contains("512.00 .. 520.00", log[1]);
    }
}
