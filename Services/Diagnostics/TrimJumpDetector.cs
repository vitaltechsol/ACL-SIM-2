namespace ACL_SIM_2.Services.Diagnostics
{
    /// <summary>
    /// Finds the control jumping during a trim: moving against the trim direction, or much faster than a trim moves it.
    /// Pure (no I/O); fed every encoder reading.
    /// </summary>
    public sealed class TrimJumpDetector
    {
        private readonly double _wrongWayUnits;
        private readonly double _fastUnitsPerMs;
        private readonly double _windowMs;
        private readonly Queue<(double Ms, double Position)> _window = new();
        private int _direction;
        private double _reference = double.NaN;
        private bool _wrongWayReported;
        private double _lastFastReportMs = double.NegativeInfinity;

        /// <summary>A second Fast report needs this much time after the previous one.</summary>
        public const double FastReportGapMs = 300;

        /// <param name="wrongWayUnits">Movement against the trim direction that counts as a jump.</param>
        /// <param name="fastUnitsPerMs">Speed that counts as a jump (a held trim moves at a fraction of it).</param>
        /// <param name="windowMs">Speed is measured over this long, so single noisy readings do not count.</param>
        public TrimJumpDetector(double wrongWayUnits, double fastUnitsPerMs, double windowMs = 50)
        {
            _wrongWayUnits = wrongWayUnits;
            _fastUnitsPerMs = fastUnitsPerMs;
            _windowMs = windowMs;
        }

        public int Direction => _direction;
        public double MaxWrongWay { get; private set; }
        public double MaxWrongWayMs { get; private set; } = double.NaN;
        public double MaxSpeed { get; private set; }
        public double MaxSpeedMs { get; private set; } = double.NaN;

        /// <summary>The trim starts or reverses toward <paramref name="direction"/> with the control at <paramref name="position"/>.</summary>
        public void SetDirection(int direction, double position)
        {
            _direction = Math.Sign(direction);
            _reference = position;
            _wrongWayReported = false;
        }

        /// <summary>Adds one reading; returns a jump when this reading shows one.</summary>
        public TrimJump? Add(double ms, double position)
        {
            TrimJump? jump = null;

            if (_direction != 0 && !double.IsNaN(_reference))
            {
                var wrongWay = (_reference - position) * _direction;
                if (wrongWay > MaxWrongWay) { MaxWrongWay = wrongWay; MaxWrongWayMs = ms; }
                if (!_wrongWayReported && wrongWay >= _wrongWayUnits)
                {
                    _wrongWayReported = true;
                    jump = new TrimJump(TrimJumpKind.WrongWay, ms, wrongWay);
                }
            }

            _window.Enqueue((ms, position));
            while (_window.Count > 2 && ms - _window.Peek().Ms > _windowMs) _window.Dequeue();
            var (oldMs, oldPosition) = _window.Peek();
            if (ms - oldMs >= _windowMs * 0.6)
            {
                var speed = (position - oldPosition) / (ms - oldMs);
                if (Math.Abs(speed) > MaxSpeed) { MaxSpeed = Math.Abs(speed); MaxSpeedMs = ms; }
                if (jump == null && Math.Abs(speed) >= _fastUnitsPerMs && ms - _lastFastReportMs >= FastReportGapMs)
                {
                    _lastFastReportMs = ms;
                    jump = new TrimJump(TrimJumpKind.Fast, ms, speed);
                }
            }

            return jump;
        }
    }
}
