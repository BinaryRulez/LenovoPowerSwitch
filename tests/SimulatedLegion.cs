using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch.Tests
{
    /// <summary>
    /// A rough Legion Pro 5 16ARX8. The fan curves are the ones that the real one publishes. The heat and the FPS are set to be
    /// close to what was measured on it: with the power of ECO in custom mode, 46 FPS, 55 W, 70 and 71 °C, 3720 rpm.
    /// </summary>
    internal sealed class SimulatedLegion : IFirmware, ICpuClock, IGpuMeter, IGameWatch
    {
        /// <summary>The faster of the two fans.</summary>
        public static readonly int[] Ladder = { 1700, 1900, 2100, 2300, 2700, 2900, 3500, 3700, 4600, 5400 };
        private static readonly int[] CpuSteps = { 67, 67, 67, 67, 72, 77, 85, 89, 92, 92 }, GpuSteps = { 53, 53, 53, 53, 56, 59, 63, 68, 74, 74 };

        public PowerMode Mode = PowerMode.Balanced;
        public byte[] Table = FanTable.For(1);
        public readonly List<byte[]> Tables = new List<byte[]>();
        public readonly List<PowerMode> Changes = new List<PowerMode>();
        public DateTime Now = new DateTime(2026, 12, 28);
        public bool MuteTemperature, FanStuck, RefusesTable, NoMeter, IgnoresPower, IgnoresCardLimit, RefusesCardLimit;

        /// <summary>What the PC does with a table below 1, 2, … 10.</summary>
        public enum LowTable { Accepts, OnlyBeforeCustomMode, Replaces, AcceptsButIgnores }
        public LowTable Low = LowTable.Accepts;

        /// <summary>How much the game asks: 1 = Witcher 3 at its highest quality.</summary>
        public double Quality = 1, CpuDemand = 60, FpsCap = 1000;
        public double Room = 25;
        public string Game;
        public bool GameClosed;
        public int CardLimit;
        private readonly Random _random = new Random(1);

        public double Cpu = 45, Gpu = 40, Rpm = 1700;

        private int Limit(PowerLimit limit) => Mode == PowerMode.Custom ? Limits[limit] : Ranges.Single(r => r.Limit == limit).Factory[Mode];
        private bool Playing => Game != null;

        private double GpuAllowed => Math.Min(Limit(PowerLimit.GpuPower), 40 + Limit(PowerLimit.GpuOffsetOnMains)) + 0.4 * Limit(PowerLimit.GpuDynamicBoost) - 0.3 * Limit(PowerLimit.GpuToCpu);
        public double GpuMhz => !Playing ? 300 : Math.Min(CardLimit > 0 && !IgnoresCardLimit ? CardLimit : 2400, 1730 * Math.Pow((GpuAllowed - 15) / 40, 0.35));
        public double GpuWatts => Playing ? 15 + 40 * Math.Pow(GpuMhz / 1730, 1 / 0.35) : 8;
        public double CpuWatts => Playing ? Math.Min(CpuDemand, Math.Min(Limit(PowerLimit.CpuInGame), Limit(PowerLimit.CpuSustained))) : 10;
        public double Mhz => Math.Min(5100, 83 * CpuWatts);
        public double Fps => Math.Min(FpsCap, Math.Min(46 / Quality * Math.Pow(GpuMhz / 1730, 0.85), 60 * Math.Pow(Mhz / 2900, 0.8)));

        public double FpsAt(double mhz) => 46 / Quality * Math.Pow(mhz / 1730, 0.85);

        public Status Second()
        {
            Now = Now.AddSeconds(1);
            double fans = Math.Pow(3700 / Math.Max(1000, Rpm), 0.35);
            double cpu = Room + (1.15 * CpuWatts + 0.1 * GpuWatts) * fans, gpu = Room + (0.72 * GpuWatts + 0.15 * CpuWatts) * fans;
            Cpu += (cpu - Cpu) / 25;
            Gpu += (gpu - Gpu) / 25;
            int Step(int[] steps, double celsius, double less) => steps.Count(t => celsius >= t - less);
            int up = Math.Max(1, Math.Max(Step(CpuSteps, Cpu, 0), Step(GpuSteps, Gpu, 0))), down = Math.Max(1, Math.Max(Step(CpuSteps, Cpu, 3), Step(GpuSteps, Gpu, 3)));
            _step = Math.Max(up, Math.Min(_step, down)); // three degrees of hysteresis
            double wanted = Ladder[(Mode == PowerMode.Custom && Low != LowTable.AcceptsButIgnores ? Table[_step - 1] : _step) - 1];
            Rpm += Math.Max(-60, Math.Min(200, (FanStuck ? 900 : wanted) - Rpm));
            return new Status
            {
                Mode = Mode, Cpu = MuteTemperature ? (int?)null : (int)Math.Round(Math.Min(100, Cpu)), Gpu = (int)Math.Round(Math.Min(87, Gpu)), Fan = (int)Rpm,
                PluggedIn = true, FanLadder = Ladder,
            };
        }
        private int _step = 1;

        GameReading IGameWatch.Read() => !Playing ? default : new GameReading { Name = Game, Fps = Fps * (0.99 + 0.02 * _random.NextDouble()) };
        public bool IsOpen(string name) => !GameClosed;
        public int? ReadMhz() => NoMeter ? (int?)null : (int)GpuMhz;
        public int? ReadHighestMhz() => NoMeter ? (int?)null : 3105;
        public int? ReadWatts() => NoMeter ? (int?)null : (int)Math.Round(GpuWatts);
        public bool LimitMhz(int mhz)
        {
            if (mhz > 0 && (RefusesCardLimit || NoMeter)) return false;
            CardLimit = mhz;
            return true;
        }
        public void Rest() { }
        public void Read(out double? mhz, out double? load) { mhz = Mhz; load = 50; }

        public PowerMode ReadMode() => Mode;
        public void ChangeMode(PowerMode mode)
        {
            if (mode != PowerMode.Custom && Array.IndexOf(PowerModes.All, mode) < 0) throw new ArgumentOutOfRangeException(nameof(mode));
            Mode = mode;
            Changes.Add(mode);
            if (mode == PowerMode.Custom && Low == LowTable.Replaces) Table = Raised(Table);
        }
        public int[] ReadFanLadder() => Ladder;
        public byte[] ReadFanTable() => Table;
        private static byte[] Raised(byte[] table) => table.Where((level, i) => level < i + 1).Any() ? FanTable.For(1) : table;
        public void WriteFanTable(byte[] levels)
        {
            if (RefusesTable) throw new InvalidOperationException("refused");
            FanTable.Bytes(levels);
            Tables.Add(levels);
            Table = Low == LowTable.Replaces || Low == LowTable.OnlyBeforeCustomMode && Mode == PowerMode.Custom ? Raised(levels) : levels;
        }
        public IReadOnlyList<FanCurve> ReadFanCurves() => new[]
        {
            new FanCurve { Mode = PowerMode.Custom, Sensor = 4, Celsius = CpuSteps, Rpm = Ladder },
            new FanCurve { Mode = PowerMode.Custom, Sensor = 5, Celsius = GpuSteps, Rpm = Ladder },
        };

        /// <summary>The values read on the real one: ECO, balanced, performance, then the range of the custom mode.</summary>
        public static readonly PowerRange[] Ranges =
        {
            Range(PowerLimit.CpuBoost, 65, 85, 125, 60, 130), Range(PowerLimit.CpuSustained, 55, 70, 75, 50, 85), Range(PowerLimit.CpuPeak, 75, 102, 145, 70, 150),
            Range(PowerLimit.CpuTemperature, 100, 100, 100, 85, 100), Range(PowerLimit.CpuInGame, 35, 55, 55, 30, 80),
            Range(PowerLimit.GpuDynamicBoost, 10, 0, 20, 0, 20), Range(PowerLimit.GpuPower, 55, 80, 120, 55, 135), Range(PowerLimit.GpuTemperature, 87, 87, 87, 75, 87),
            Range(PowerLimit.GpuOffsetOnMains, 20, 55, 55, 15, 60), Range(PowerLimit.GpuToCpu, 15, 0, 0, 0, 15),
        };

        private static PowerRange Range(PowerLimit limit, int eco, int balanced, int performance, int min, int max) => new PowerRange
        {
            Limit = limit, Min = min, Max = max, Step = 1,
            Factory = new Dictionary<PowerMode, int> { [PowerMode.Eco] = eco, [PowerMode.Balanced] = balanced, [PowerMode.Performance] = performance },
        };

        public readonly Dictionary<PowerLimit, int> Limits = Ranges.ToDictionary(r => r.Limit, r => r.Factory[PowerMode.Balanced]);
        public IReadOnlyList<PowerRange> ReadPowerRanges() => Ranges;
        public void WritePower(PowerLimit limit, int value)
        {
            var range = Ranges.Single(r => r.Limit == limit);
            if (value < range.Min || value > range.Max) throw new ArgumentOutOfRangeException(limit + " = " + value);
            if (Mode != PowerMode.Custom) throw new InvalidOperationException("custom mode only");
            if (!IgnoresPower) Limits[limit] = value;
        }
        public int? ReadPower(PowerLimit limit) => limit == PowerLimit.CpuPeak ? 0 : Limits[limit];
    }
}
