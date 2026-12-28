using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// Keeps one chip below the temperature at which the fans would speed up. This class only decides how many steps its
    /// power must be cut by, from one reading per second. Heat is slow: it moves by small steps, and waits for the effect.
    /// </summary>
    internal sealed class HeatGovernor
    {
        private const int Patience = 5, Wait = 15, FirstProbe = 45, LongestProbe = 960, IdleSeconds = 120;

        private double? _smooth;
        private int _hot, _cool, _idle, _sinceChange = Wait, _sinceProbe, _probe = FirstProbe, _stuck;
        private bool _probing;

        public int Cut { get; private set; }

        /// <summary>Everything is cut, and it is still too hot.</summary>
        public bool Exhausted => _stuck >= 30;

        /// <param name="limit">The highest temperature allowed.</param>
        /// <param name="most">Steps available.</param>
        public void Add(int celsius, int limit, int most)
        {
            _smooth = _smooth + 0.3 * (celsius - _smooth) ?? celsius;
            _sinceChange++;
            _sinceProbe++;
            _idle = celsius < limit - 15 ? _idle + 1 : 0;
            if (_idle >= IdleSeconds) // the next game may be lighter: forget what was found
            {
                Cut = 0;
                _probe = FirstProbe;
                _probing = false;
            }
            double excess = _smooth.Value - limit;
            _stuck = excess > 0.5 && Cut >= most ? _stuck + 1 : 0;
            if (excess > 0.5)
            {
                _cool = 0;
                if (++_hot < Patience || _sinceChange < Wait || Cut >= most) return;
                if (_probing && _sinceProbe < 120) _probe = Math.Min(LongestProbe, 2 * _probe); // it was given back too early
                _probing = false;
                Cut = Math.Min(most, Cut + (excess > 4 ? 3 : excess > 2 ? 2 : 1));
                _sinceChange = _hot = 0;
                return;
            }
            _hot = Math.Max(0, _hot - 1);
            if (Cut == 0 || excess > -1.5 || ++_cool < _probe) return;
            Cut--;
            _cool = _sinceChange = _sinceProbe = 0;
            _probing = true;
        }
    }

    /// <summary>The temperatures not to reach.</summary>
    internal struct HeatLimits
    {
        /// <summary>Close to the limits of the PC, whatever the fans do. It slows the chips down by itself at 100 and 87 °C.</summary>
        public const int HardCpu = 95, HardGpu = 84;

        public int Cpu, Gpu;

        /// <summary>Just below the temperatures at which the firmware asks for more than this fan level.</summary>
        public static HeatLimits For(IReadOnlyList<FanCurve> curves, int level)
        {
            int Of(int sensor, int hard)
            {
                var steps = curves.FirstOrDefault(c => c.Mode == PowerMode.Custom && c.Sensor == sensor)?.Celsius;
                return steps?.Length == FanTable.Levels && level < FanTable.Levels ? Math.Min(hard, steps[level] - 1) : hard;
            }
            return new HeatLimits { Cpu = Of(4, HardCpu), Gpu = Of(5, HardGpu) };
        }

        /// <param name="celsius">Neither chip above this; 0 for no such limit.</param>
        public HeatLimits AtMost(int celsius) => celsius == 0 ? this : new HeatLimits { Cpu = Math.Min(Cpu, celsius), Gpu = Math.Min(Gpu, celsius) };

        public bool Allow(double cpu, double gpu) => cpu <= Cpu + 0.5 && gpu <= Gpu + 0.5;

        /// <summary>Clearly faster than a fan level: 40 % of the way to the next one.</summary>
        public static double TooFast(int[] ladder, int level) =>
            level < ladder.Length ? ladder[level - 1] + 0.4 * (ladder[level] - ladder[level - 1]) : double.MaxValue;
    }
}
