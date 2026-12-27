using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch.Tests
{
    /// <summary>
    /// A rough Legion: heat sink and processor warm up with the frequency, the fans follow the ten temperature steps of
    /// the firmware with the table received, and slow down with a delay. The values are plausible, not measured.
    /// </summary>
    internal sealed class SimulatedLegion : IFirmware, ICpuCap, ICpuClock, IGpuMeter, IGameWatch, ISurroundings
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
        public double GpuWatts => Game != null ? 15 + 95 * GpuBusy * Math.Pow(GpuMhz / 2300, 2.5) : Math.Min(GpuDemand, Mode == PowerMode.Custom && !IgnoresPower ? Limits[PowerLimit.GpuPower] : 80);
        public double Gpu => Game != null ? Math.Min(87, Sink + 0.12 * GpuWatts) : Sink + 0.12 * GpuWatts;
        public bool NoMeter, IgnoresPower;

        /// <summary>A game in front: its FPS are the ones of the slowest of the two chips, with a little noise.</summary>
        public string Game;
        public bool GameClosed, IgnoresCardLimit, RefusesCardLimit;
        /// <summary>In ECO, the power limits written are really applied.</summary>
        public bool EcoTakesPower;
        /// <summary>The same, when the identifier has the mode.</summary>
        public bool EcoTakesPowerWithMode;
        /// <summary>In ECO, 60 FPS at most: from the firmware, or from a Lenovo service present when ECO is chosen.</summary>
        public bool FirmwareLimitsFps, ServiceLimitsFps, NoService;
        private bool _limited, _paused;
        public int Resumed;
        public int ReadHz() => 144;
        public Dictionary<string, string> Snapshot() => new Dictionary<string, string> { ["always"] = "1", ["time"] = Now.ToString("s"), ["limiter"] = Mode == PowerMode.Eco ? "on" : "off" };
        public string[] LenovoPrograms() => new[] { "LenovoVantage" };
        public string[] PauseLenovo() { _paused = !NoService; return NoService ? new string[0] : new[] { "LenovoVantageService" }; }
        public void ResumeLenovo(bool afterCrash) { if (_paused || afterCrash) Resumed++; _paused = false; }

        public string TryPower(PowerLimit limit, int value, PowerMode inIdentifier)
        {
            Written.Add(new KeyValuePair<PowerLimit, int>(limit, value));
            if (inIdentifier == PowerMode.Unknown && Mode == PowerMode.Balanced) throw new InvalidOperationException("this would change balanced");
            if (inIdentifier == PowerMode.Unknown ? EcoTakesPower : EcoTakesPowerWithMode) EcoLimits[limit] = value;
            return null;
        }
        public int? ReadPower(PowerLimit limit, PowerMode inIdentifier) => EcoLimits[limit];
        public string ReadFanTable() => string.Join(",", Table);
        public string Describe() => "82WM, BIOS LPCN59WW";
        /// <summary>In custom mode, one step louder than ECO.</summary>
        public IReadOnlyList<FanCurve> ReadFanCurves() => new[] { PowerMode.Eco, PowerMode.Balanced, PowerMode.Custom }.Select(mode => new FanCurve
        {
            Mode = mode, Sensor = 4, Celsius = Steps, Rpm = Enumerable.Range(0, 10).Select(i => Ladder[mode == PowerMode.Eco ? Math.Max(0, i - 2) : i]).ToArray(),
        }).ToArray();
        /// <summary>1 = the quality in which balanced gives 60 FPS and ECO 52.</summary>
        public double Quality = 1, FpsCap = 1000;
        public int CardLimit;
        public double GpuBusy = 1;
        private readonly Random _random = new Random(1);
        private double GpuLimit => Mode == PowerMode.Eco ? EcoTakesPower || EcoTakesPowerWithMode ? EcoLimits[PowerLimit.GpuPower] : 55 : Mode == PowerMode.Custom ? Limits[PowerLimit.GpuPower] : Mode == PowerMode.Balanced ? 80 : 120;
        private double GpuMhz => Math.Min(CardLimit > 0 && !IgnoresCardLimit ? CardLimit : 2300, 2300 * Math.Pow((GpuLimit - 15) / 95, 0.4));
        public double Fps => Math.Min(Mode == PowerMode.Eco && _limited ? 60 : FpsCap, Math.Min(60 / Quality * Math.Pow(GpuMhz / 1976, 0.85), Math.Max(110, 110 / Quality) * Mhz / 5100));
        public readonly Dictionary<PowerLimit, int> EcoLimits = Ranges.ToDictionary(r => r.Limit, r => r.Factory[PowerMode.Eco]);

        GameReading IGameWatch.Read() => Game == null ? default : new GameReading { Name = Game, Fps = Fps * (0.99 + 0.02 * _random.NextDouble()) };
        public bool IsOpen(string name) => !GameClosed;
        public int? ReadMhz() => NoMeter ? (int?)null : (int)GpuMhz;
        public bool LimitMhz(int mhz)
        {
            if (mhz > 0 && (RefusesCardLimit || NoMeter)) return false;
            CardLimit = mhz;
            return true;
        }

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
                double wanted = Ladder[(Mode == PowerMode.Custom ? Table[step] : Mode == PowerMode.Eco ? Math.Max(1, step - 1) : step + 1) - 1];
                if (FanStuck) wanted = 900;
                Rpm += Math.Max(-60, Math.Min(200, wanted - Rpm));
            }
            return new Status { Mode = Mode, Cpu = MuteTemperature ? (int?)null : (int)Math.Round(Cpu), Gpu = (int)Math.Round(Gpu), Fan = (int)Rpm, PluggedIn = true, FanLadder = Ladder };
        }

        public PowerMode ReadMode() => Mode;
        public void ChangeMode(PowerMode mode) 
        {
            Mode = mode;
            Changes.Add(mode);
            _limited = FirmwareLimitsFps || ServiceLimitsFps && !_paused;
            foreach (var range in Ranges) EcoLimits[range.Limit] = range.Factory[PowerMode.Eco]; // the firmware starts from its own values
        }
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
            Range(PowerLimit.GpuOffsetOnMains, 20, 55, 55, 15, 60), Range(PowerLimit.GpuToCpu, 15, 0, 0, 0, 15),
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
            if (Mode == PowerMode.Eco)
            {
                EcoLimits[limit] = value;
                Written.Add(new KeyValuePair<PowerLimit, int>(limit, value));
                return;
            }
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
