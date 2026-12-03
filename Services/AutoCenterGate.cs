using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ACL_SIM_2.Services
{
    /// <summary>Startup state of one enabled axis, as seen by auto-center.</summary>
    /// <param name="Axis">Axis name.</param>
    /// <param name="HasManager">The axis manager (Modbus connection) has been created.</param>
    /// <param name="ServoReady">The motor driver is connected and has answered a register read.</param>
    /// <param name="ProSimValueReceived">ProSim has sent this axis's position at least once.</param>
    public readonly record struct AxisReadiness(string Axis, bool HasManager, bool ServoReady, bool ProSimValueReceived);

    /// <summary>
    /// Decides when "Auto center axis on startup" may run: ProSim connected, and for every enabled axis the motor
    /// driver answering and the ProSim axis position received. Centering before that either does nothing (no axis
    /// managers yet), fails immediately (driver not answering) or starts from a bogus ProSim value of 0.
    /// </summary>
    public static class AutoCenterGate
    {
        public const int DefaultTimeoutMs = 30000;
        public const int DefaultPollMs = 250;

        /// <summary>What auto-center is still waiting for; empty when ready.</summary>
        public static IReadOnlyList<string> WaitingFor(bool proSimConnected, IEnumerable<AxisReadiness> enabledAxes)
        {
            var waiting = new List<string>();
            if (!proSimConnected) waiting.Add("ProSim connection");

            foreach (var a in enabledAxes)
            {
                if (!a.HasManager) waiting.Add($"{a.Axis} motor setup");
                else if (!a.ServoReady) waiting.Add($"{a.Axis} motor driver");
                if (!a.ProSimValueReceived) waiting.Add($"{a.Axis} ProSim position");
            }
            return waiting;
        }

        /// <summary>
        /// Polls <paramref name="check"/> until it reports nothing to wait for (returns true) or the timeout passes
        /// (returns false). Logs what is still pending every few seconds.
        /// </summary>
        public static async Task<bool> WaitUntilReadyAsync(
            Func<IReadOnlyList<string>> check,
            Action<string>? log = null,
            int timeoutMs = DefaultTimeoutMs,
            int pollMs = DefaultPollMs,
            Func<int, CancellationToken, Task>? delay = null,
            CancellationToken ct = default)
        {
            delay ??= (ms, token) => Task.Delay(ms, token);
            const int LogEveryMs = 3000;
            var lastLogged = -LogEveryMs;

            for (var waited = 0; ; waited += pollMs)
            {
                var pending = check();
                if (pending.Count == 0) return true;

                if (waited >= timeoutMs)
                {
                    log?.Invoke($"[Center] Auto-center: gave up waiting after {timeoutMs / 1000} s for {string.Join(", ", pending)}");
                    return false;
                }

                if (waited - lastLogged >= LogEveryMs)
                {
                    log?.Invoke($"[Center] Auto-center waiting for {string.Join(", ", pending)}...");
                    lastLogged = waited;
                }

                await delay(pollMs, ct).ConfigureAwait(true);
            }
        }
    }
}
