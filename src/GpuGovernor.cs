using System;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// Looks for the highest power of the graphics card that keeps the fans at the speed asked for. This class only
    /// decides, from one reading per second. Heat is slow: it changes the power by small steps, and waits for the effect.
    /// </summary>
    internal sealed class GpuGovernor
    {
        private const int StepWatts = 5, Patience = 5, Wait = 20, FirstProbe = 40, LongestProbe = 960, IdleSeconds = 180;

        private readonly PowerRange _range;
        private readonly int _celsius;
        private readonly int _middle;
        private readonly double _tooFast, _muchTooFast;
        private double? _smoothFan;
        private double _oldFan;
        private int _tooHotFor, _quietFor, _sinceChange = Wait, _sinceProbe, _probe = FirstProbe, _idle;
        private bool _probing;

        /// <param name="max">The power chosen by the user, never exceeded.</param>
        /// <param name="ladder">The ten speeds of the fan.</param>
        /// <param name="previous">Goes on from what it had found; null when there is none.</param>
        public GpuGovernor(PowerRange range, int max, int celsius, int[] ladder, int fanLevel, GpuGovernor previous = null)
        {
            _range = range;
            Max = max;
            _middle = range.Snap((range.Min + max) / 2);
            _celsius = celsius;
            _tooFast = Between(ladder, fanLevel);
            _muchTooFast = Between(ladder, fanLevel + 1);
            Limit = previous != null && previous.Reduced ? Math.Min(previous.Limit, max) : max;
        }

        /// <summary>Clearly faster than a level: 40 % of the way to the next one.</summary>
        private static double Between(int[] ladder, int level) =>
            level < ladder.Length ? ladder[level - 1] + 0.4 * (ladder[level] - ladder[level - 1]) : double.MaxValue;

        public int Max { get; }

        /// <summary>The power to apply now, in watts.</summary>
        public int Limit { get; private set; }

        public bool Reduced => Limit < Max;

        /// <summary>Reduced for its own temperature, not for the fans.</summary>
        public bool HeldByTemperature { get; private set; }

        /// <summary>
        /// It has given half of its range: the processor is next. A game loses less from a slower processor than from a
        /// graphics card at its lowest.
        /// </summary>
        public bool GaveItsShare => Limit <= _middle;

        /// <summary>Nothing more can be gained from the graphics card.</summary>
        public bool AtLowest => Limit <= _range.Min;

        /// <param name="busy">The graphics card works.</param>
        /// <param name="blamed">It is the one to slow down, rather than the processor.</param>
        /// <param name="processorHeld">The processor is already slowed down for the fans.</param>
        /// <param name="processorExhausted">It should not go lower.</param>
        /// <param name="watts">Power measured; null when unknown.</param>
        public void Add(int fanRpm, int? celsius, int? watts, bool busy, bool blamed, bool processorHeld, bool processorExhausted)
        {
            _smoothFan = _smoothFan + 0.25 * (fanRpm - _smoothFan) ?? fanRpm;
            double fan = _smoothFan.Value;
            bool slowing = _oldFan - fan >= 10; // on their way down: give them time
            _oldFan = fan;
            _sinceChange++;
            _sinceProbe++;

            if (!busy)
            {
                _tooHotFor = _quietFor = 0;
                // The next game may be lighter: forget what was found.
                if (++_idle >= IdleSeconds && Reduced)
                {
                    Limit = Max;
                    _probe = FirstProbe;
                    _probing = false;
                }
                return;
            }
            _idle = 0;

            bool tooHot = blamed && fan > _tooFast || celsius > _celsius + 2; // the firmware normally holds the temperature by itself
            if (tooHot)
            {
                _quietFor = 0;
                if (slowing || ++_tooHotFor < Patience || _sinceChange < Wait || AtLowest) return;
                if (_probing && _sinceProbe < 4 * Wait) _probe = Math.Min(LongestProbe, 2 * _probe);
                _probing = false;
                HeldByTemperature = !(blamed && fan > _tooFast);
                // A limit above what the card uses would change nothing.
                int lowest = blamed && !(celsius > _celsius + 2) && !processorExhausted ? _middle : _range.Min;
                if (Limit <= lowest) return;
                int from = watts.HasValue ? Math.Min(Limit, Math.Max(_range.Min, watts.Value + StepWatts)) : Limit;
                Set(Math.Max(lowest, Below(from, fan > _muchTooFast ? 2 * StepWatts : StepWatts)));
                return;
            }
            _tooHotFor = Math.Max(0, _tooHotFor - 1);
            if (!Reduced || processorHeld && !(processorExhausted && Limit < _middle) || fan > _tooFast) return;
            if (watts < Limit - 2 * StepWatts) return; // more power would not be used, and nothing would be learnt
            if (++_quietFor < _probe) return;
            _quietFor = 0;
            _probing = true;
            _sinceProbe = 0;
            Set(Math.Min(Max, Above(Limit, StepWatts)));
        }

        private int Below(int from, int watts)
        {
            for (int value = from - watts; value > _range.Min; value--)
                if (_range.Snap(value) < Limit) return _range.Snap(value);
            return _range.Min;
        }

        private int Above(int from, int watts)
        {
            for (int value = from + watts; value < _range.Max; value++)
                if (_range.Snap(value) > Limit) return _range.Snap(value);
            return _range.Max;
        }

        private void Set(int limit)
        {
            Limit = limit;
            _sinceChange = _tooHotFor = 0;
        }
    }
}
