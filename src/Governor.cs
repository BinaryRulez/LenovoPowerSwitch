using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>What holds the processor back.</summary>
    internal enum Constraint
    {
        None,
        Temperature,
        Fan,
    }

    /// <summary>What the processor does about the speed of the fans, when a graphics card also heats.</summary>
    internal enum FanDuty
    {
        /// <summary>It slows down when they are too fast.</summary>
        Watch,
        /// <summary>It stays as it is: the graphics card acts.</summary>
        Hold,
        /// <summary>It slowly gets its speed back: the graphics card acts.</summary>
        Release,
    }

    /// <summary>
    /// Looks for the highest processor frequency that respects a temperature and a fan speed, and follows it as the load
    /// changes. This class only decides, from one reading per second; TargetControl does the work.
    /// - Temperature: the frequency goes down while the processor is too hot, and up again while it is cool enough.
    /// - Fan: the firmware speeds the fans up when the PC gets hot. When they run faster than asked, the temperature to
    ///   hold is lowered until they come back, then raised again from time to time, less and less often if it fails.
    /// </summary>
    internal sealed class Governor
    {
        public const uint StepMhz = 100;
        private const int Period = 3, FanPatience = 5, FirstProbe = 60, LongestProbe = 960, LowestCeiling = 45;

        private readonly double _celsius;
        private readonly double _tooFast, _known;
        private readonly uint _lowest;
        private readonly Queue<double> _fans = new Queue<double>();
        private double _ceiling, _peak;
        private double? _smooth, _smoothFan;
        private int _sinceChange, _tooFastFor, _quietFor, _probe = FirstProbe, _ignored, _spikes, _stuck;
        private bool _probing, _exhausted, _binding = true;

        /// <param name="fanRpm">The speed asked for.</param>
        /// <param name="nextRpm">The next speed of the firmware; 0 when there is none.</param>
        /// <param name="previous">Goes on from what it had found; null when there is none.</param>
        public Governor(int celsius, int fanRpm, int nextRpm, int baseMhz, Governor previous = null)
        {
            _known = baseMhz > 0 ? baseMhz : 2400;
            _ceiling = _celsius = celsius;
            _tooFast = nextRpm > fanRpm ? fanRpm + 0.4 * (nextRpm - fanRpm) : double.MaxValue;
            _lowest = (uint)Math.Max(800, Math.Floor(0.4 * _known / StepMhz) * StepMhz);
            _peak = Math.Max(1.4 * _known, previous?._peak ?? 0); // about the turbo of a laptop: a limit is only removed once it changes nothing
            Limit = previous?.Limit ?? 0;
        }

        /// <summary>The frequency limit to apply now, in MHz; 0 = none.</summary>
        public uint Limit { get; private set; }

        public Constraint Constraint => Limit == 0 || !_binding ? Constraint.None : _ceiling < _celsius ? Constraint.Fan : Constraint.Temperature;

        /// <summary>Below about its base frequency: going lower would slow a game down more than the graphics card would.</summary>
        public bool Exhausted => _exhausted;

        /// <summary>Slowed down for the fans.</summary>
        public bool HeldByFan => _ceiling < _celsius;

        /// <summary>The temperature to hold: the one asked for, or lower to keep the fans slow enough.</summary>
        public int Ceiling => (int)Math.Round(_ceiling);

        /// <summary>The lowest frequency is not enough, for example when the graphics card gives most of the heat.</summary>
        public bool CannotHold => _stuck >= 30;

        /// <summary>The processor runs faster than the limit asks: Windows or the firmware does not apply it.</summary>
        public bool Ignored => _ignored >= 5;

        public void Add(double celsius, int fanRpm, double? mhz, double? load, FanDuty duty = FanDuty.Watch)
        {
            _smooth = _smooth + 0.4 * (celsius - _smooth) ?? celsius;
            if (mhz > _peak) _peak = mhz.Value;
            _smoothFan = _smoothFan + 0.25 * (fanRpm - _smoothFan) ?? fanRpm; // the fans hesitate between two speeds
            if (_exhausted ? Limit == 0 || Limit > 0.95 * _known : Limit > 0 && Limit <= 0.8 * _known) _exhausted = !_exhausted;
            if (duty == FanDuty.Watch) WatchFan(_smoothFan.Value);
            else if (duty == FanDuty.Release) _ceiling = Math.Min(_celsius, _ceiling + 0.05);
            _binding = !(mhz < Limit - 1.5 * StepMhz); // slower for another reason: little to do, or its power limit

            _sinceChange++;
            _spikes = celsius >= _ceiling + 8 ? _spikes + 1 : 0;
            double excess = _smooth.Value - (_ceiling - 1); // one degree of margin
            _stuck = Limit == _lowest && (excess > 1.5 || duty == FanDuty.Watch && _smoothFan > _tooFast) ? _stuck + 1 : 0;
            if (_sinceChange < Period && !(_spikes == 2 && excess > 0)) return;

            if (Limit > 0 && load > 50) _ignored = mhz > 1.15 * Limit ? _ignored + 1 : 0;
            // While the graphics card acts for the fans, the processor stays usable, unless it is too hot itself.
            uint floor = duty == FanDuty.Watch || _smooth > _celsius ? _lowest : Math.Max(_lowest, (uint)(0.75 * _known / StepMhz) * StepMhz);
            if (Limit > 0 && Limit < floor) Set(Math.Min(floor, Limit + 2 * StepMhz));
            else if (excess > 0.5) Lower(excess, mhz, floor);
            else if (excess < -1.2 && Limit > 0 && !(load < 10) && (_binding || Limit >= _peak)) Raise(excess);
        }

        private void Lower(double excess, double? mhz, uint floor)
        {
            if (Limit > 0 && Limit <= floor) return;
            uint step = (uint)Math.Max(1, Math.Min(4, Math.Round(excess / 3))) * StepMhz;
            // A limit above the frequency that the processor reaches anyway would change nothing.
            double from = Limit == 0 ? mhz ?? _peak : Limit;
            Set(Math.Max(floor, (uint)(Math.Max(0, from - step) / StepMhz) * StepMhz));
        }

        private void Raise(double excess)
        {
            uint limit = Limit + (excess < -8 ? 2u : 1u) * StepMhz;
            Set(limit > _peak + StepMhz ? 0 : limit);
        }

        private void Set(uint limit)
        {
            Limit = limit;
            _sinceChange = 0;
        }

        private void WatchFan(double rpm)
        {
            _fans.Enqueue(rpm);
            if (_fans.Count > FanPatience) _fans.Dequeue();
            if (rpm > _tooFast)
            {
                _quietFor = 0;
                bool slowing = _fans.Peek() - rpm >= 50; // on their way down: give them time
                if (slowing || ++_tooFastFor < FanPatience) return;
                _tooFastFor = 0;
                if (_probing) _probe = Math.Min(LongestProbe, 2 * _probe);
                _probing = false;
                // From the current temperature: the old ceiling may be far above it.
                _ceiling = Math.Max(LowestCeiling, Math.Min(_ceiling, _smooth.Value) - 2);
                return;
            }
            _tooFastFor = Math.Max(0, _tooFastFor - 1);
            if (_ceiling >= _celsius) return;
            // Only the time spent close to the ceiling tells whether the fans accept it.
            if (_smooth < _ceiling - 4) return;
            if (++_quietFor < _probe) return;
            _quietFor = 0;
            _probing = true;
            _ceiling = Math.Min(_celsius, _ceiling + 1);
        }
    }
}
