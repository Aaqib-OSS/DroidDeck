using System;

namespace DroidDeck.Lib
{
    /// <summary>Balde de fichas: aceita rajadas ate "burst" e depois "perSecond" por segundo.</summary>
    internal sealed class RateGate
    {
        private readonly double _perSecond;
        private readonly double _burst;
        private readonly Func<long> _clock;
        private readonly object _lock = new();
        private double _tokens;
        private long _refilled;

        public RateGate(double perSecond, double burst, Func<long>? clock = null)
        {
            _perSecond = perSecond;
            _burst = burst;
            _clock = clock ?? (() => Environment.TickCount64);
            _tokens = burst;
            _refilled = _clock();
        }

        public bool TryTake()
        {
            lock (_lock)
            {
                var now = _clock();
                _tokens = Math.Min(_burst, _tokens + (now - _refilled) / 1000.0 * _perSecond);
                _refilled = now;
                if (_tokens < 1) return false;
                _tokens--;
                return true;
            }
        }
    }
}
