using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch.Tests
{
    /// <summary>
    /// A rough Legion: heat sink and processor warm up with the frequency, the fans follow the ten temperature steps of
    /// the firmware with the table received, and slow down with a delay. The values are plausible, not measured.
    /// </summary>
    internal sealed class SimulatedLegion : IFirmware, ICpuCap, ICpuClock, IGpuMeter
    {
        public static readonly int[] Ladder = { 1700, 1900, 2100, 2300, 2700, 3000, 3500, 3800, 4600, 5400 };
        private static readonly int[] Steps = { 0, 50, 56, 62, 68, 74, 80, 86, 92, 97 };

        private int _step;

        public PowerMode Mode = PowerMode.Performance;
        public byte[] Table = FanTable.For(1);
        public uint Cap;
        public int Restored, TablesWritten;
        public bool IgnoresCap, MuteTemperature, FanStuck, RefusesTable;
        public double Load = 100, GpuDemand;
        /// <summary>The graphics card: warmer than the heat sink, up to its limit. NoMeter: no NVIDIA driver answers.</summary>
        public double GpuWatts => Math.Min(GpuDemand, Mode == PowerMode.Custom && !IgnoresPower ? Limits[PowerLimit.GpuPower] : 80);
        public double Gpu => Sink + 0.12 * GpuWatts;
        public bool NoMeter, IgnoresPower;
        public DateTime Now = new DateTime(2026, 12, 27);
        public double Sink = 45, Rpm = 1700;
        public double Mhz => Load < 10 ? 1500 : Math.Min(IgnoresCap || Cap == 0 ? 5100 : Cap, 5100);
        private double Watts => 8 + Load / 100 * 100 * Math.Pow(Mhz / 5100, 2.6);
        public double Cpu => Math.Min(100, Sink + 0.33 * Watts);
        public readonly List<PowerMode> Changes = new List<PowerMode>();

        public Status Second(int count = 1)
        {
            for (int i = 0; i < count; i++)
            {
                Now = Now.AddSeconds(1);
                double cooling = 0.9 + 1.6 * Rpm / 5400; // W per degree
                Sink += (Watts + GpuWatts - cooling * (Sink - 25)) / 90;
                int up = Steps.Count(t => Cpu >= t) - 1, down = Steps.Count(t => Cpu >= t - 3) - 1;
                int step = _step = Math.Max(up, Math.Min(_step, down)); // three degrees of hysteresis
                double wanted = Ladder[(Mode == PowerMode.Custom ? Table[step] : step + 1) - 1];
                if (FanStuck) wanted = 900;
                Rpm += Math.Max(-60, Math.Min(200, wanted - Rpm));
            }
            return new Status { Mode = Mode, Cpu = MuteTemperature ? (int?)null : (int)Math.Round(Cpu), Gpu = (int)Math.Round(Gpu), Fan = (int)Rpm, PluggedIn = true, FanLadder = Ladder };
        }

        public PowerMode ReadMode() => Mode;
        public void ChangeMode(PowerMode mode) { Mode = mode; Changes.Add(mode); }
        public int[] ReadFanLadder() => Ladder;
        public void WriteFanTable(byte[] levels)
        {
            if (RefusesTable) throw new InvalidOperationException("refused");
            FanTable.Bytes(levels);
            Table = levels;
            TablesWritten++;
        }

        /// <summary>The values read on a Legion Pro 5 16ARX8: ECO, balanced, performance, then the range of the custom mode.</summary>
        public static readonly PowerRange[] Ranges =
        {
            Range(PowerLimit.CpuBoost, 65, 85, 125, 60, 130), Range(PowerLimit.CpuSustained, 55, 70, 75, 50, 85), Range(PowerLimit.CpuPeak, 75, 102, 145, 70, 150),
            Range(PowerLimit.CpuTemperature, 100, 100, 100, 85, 100), Range(PowerLimit.WholeChip, 0, 0, 0, 0, 0), Range(PowerLimit.CpuInGame, 35, 55, 55, 30, 80),
            Range(PowerLimit.GpuDynamicBoost, 10, 0, 20, 0, 20), Range(PowerLimit.GpuPower, 55, 80, 120, 55, 135), Range(PowerLimit.GpuTemperature, 87, 87, 87, 75, 87),
            Range(PowerLimit.GpuOffsetOnMains, 20, 55, 55, 15, 60), Range(PowerLimit.CpuToGpu, 15, 0, 0, 0, 15),
        };

        private static PowerRange Range(PowerLimit limit, int eco, int balanced, int performance, int min, int max) => new PowerRange
        {
            Limit = limit, Min = min, Max = max, Step = 1,
            Factory = new Dictionary<PowerMode, int> { [PowerMode.Eco] = eco, [PowerMode.Balanced] = balanced, [PowerMode.Performance] = performance },
        };

        public readonly Dictionary<PowerLimit, int> Limits = Ranges.ToDictionary(r => r.Limit, r => r.Factory[PowerMode.Balanced]);
        public readonly List<KeyValuePair<PowerLimit, int>> Written = new List<KeyValuePair<PowerLimit, int>>();
        public IReadOnlyList<PowerRange> ReadPowerRanges() => Ranges;
        public void WritePower(PowerLimit limit, int value)
        {
            var range = Ranges.Single(r => r.Limit == limit);
            if (value < range.Min || value > range.Max || range.Max == range.Min) throw new ArgumentOutOfRangeException(limit + " = " + value);
            if (Mode != PowerMode.Custom) throw new InvalidOperationException("custom mode only");
            if (!IgnoresPower) Limits[limit] = value;
            Written.Add(new KeyValuePair<PowerLimit, int>(limit, value));
        }
        public int? ReadPower(PowerLimit limit) => limit == PowerLimit.CpuPeak ? 0 : Limits[limit];
        public int? ReadWatts() => NoMeter ? (int?)null : (int)Math.Round(GpuWatts);
        public int Rests;
        public void Rest() => Rests++;
        public void Set(uint mhz) => Cap = mhz;
        public void Restore() { Cap = 0; Restored++; }
        public void Read(out double? mhz, out double? load) { mhz = Mhz; load = Load; }
    }
}
