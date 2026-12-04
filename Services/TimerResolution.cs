using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ACL_SIM_2.Services
{
    /// <summary>
    /// Raises the Windows timer resolution to 1 ms while held. By default Windows wakes timed waits on a ~15.6 ms tick,
    /// so a 10 ms <c>Task.Delay</c> really waits ~15.6 ms. Since Windows 10 2004 this only affects this process.
    /// Each instance must be disposed once; Windows counts nested requests.
    /// </summary>
    public sealed class TimerResolution : IDisposable
    {
        private const uint PeriodMs = 1;
        private int _held;

        private TimerResolution(bool held) => _held = held ? 1 : 0;

        /// <summary>Requests 1 ms resolution. Never throws; if the request fails, the returned instance does nothing.</summary>
        public static TimerResolution Request1Ms()
        {
            try { return new TimerResolution(timeBeginPeriod(PeriodMs) == 0); }
            catch { return new TimerResolution(false); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _held, 0) == 0) return;
            try { timeEndPeriod(PeriodMs); } catch { }
        }

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);
    }
}
