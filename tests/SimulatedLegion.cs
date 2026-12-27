using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch.Tests
{
    /// <summary>
    /// A rough Legion: heat sink and processor warm up with the frequency, the fans follow the ten temperature steps of
    /// the firmware with the table received, and slow down with a delay. The values are plausible, not measured.
    /// </summary>
    internal sealed class SimulatedLegion : IFirmware, ICpuCap, ICpuClock
    {
        public static readonly int[] Ladder = { 1700, 1900, 2100, 2300, 2700, 3000, 3500, 3800, 4600, 5400 };
        private static readonly int[] Steps = { 0, 50, 56, 62, 68, 74, 80, 86, 92, 97 };

        private int _step;

        public PowerMode Mode = PowerMode.Performance;
        public byte[] Table = FanTable.For(1);
        public uint Cap;
        public int Restored, TablesWritten;
        public bool IgnoresCap, MuteTemperature, FanStuck, RefusesTable;
        public double Load = 100, GpuWatts;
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
            return new Status { Mode = Mode, Cpu = MuteTemperature ? (int?)null : (int)Math.Round(Cpu), Gpu = 55, Fan = (int)Rpm, PluggedIn = true, FanLadder = Ladder };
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
        public PowerMode Power;
        public void UsePowerOf(PowerMode mode, out int? sustained, out int? boost)
        {
            Power = mode;
            sustained = mode == PowerMode.Eco ? 55 : 100;
            boost = sustained + 25;
        }
        public void Set(uint mhz) => Cap = mhz;
        public void Restore() { Cap = 0; Restored++; }
        public void Read(out double? mhz, out double? load) { mhz = Mhz; load = Load; }
    }
}
