using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>The settings of the "Perso" mode: a fan speed, which is the only target, and limits.</summary>
    internal struct Target
    {
        /// <summary>The factory mode it was copied from. It gives the limits that are not in Power, and is put back at the end.</summary>
        public PowerMode Copied;
        /// <summary>The limits chosen by the user, null for none. Never changed, only replaced.</summary>
        public IReadOnlyDictionary<PowerLimit, int> Power;
        /// <summary>Highest frequency of the graphics card, in MHz; 0 = no limit.</summary>
        public int GpuMhz;
        /// <summary>1 to 10, the levels of the firmware.</summary>
        public int FanLevel;
        /// <summary>The fans must never go above FanTable.CapLevel, even when the PC gets hot.</summary>
        public bool Capped;
        /// <summary>Neither chip should get hotter, when LimitsHeat is set.</summary>
        public int MaxCelsius;
        public bool LimitsHeat;

        /// <summary>0 for no limit.</summary>
        public int Most => LimitsHeat ? MaxCelsius : 0;

        public Target Checked() => new Target
        {
            Copied = Array.IndexOf(PowerModes.All, Copied) < 0 ? PowerMode.Balanced : Copied,
            Power = Power, // checked against the firmware by PowerPlan
            GpuMhz = GpuMhz <= 0 ? 0 : Math.Max(LowestGpuMhz, GpuMhz),
            FanLevel = Math.Max(1, Math.Min(Capped ? FanTable.CapLevel : FanTable.Levels, FanLevel)),
            Capped = Capped,
            MaxCelsius = MaxCelsius == 0 ? 80 : Math.Max(LowestCelsius, Math.Min(HeatLimits.HardCpu, MaxCelsius)),
            LimitsHeat = LimitsHeat,
        };

        public const int LowestGpuMhz = 900, LowestCelsius = 60;
    }

    internal static class FanTable
    {
        public const int Levels = 10;

        /// <summary>About 3700 rpm. The firmware itself starts its custom mode with 1, 2, … 8, 8, 8.</summary>
        public const int CapLevel = 8;

        /// <summary>
        /// The fan level for each of the ten temperature steps of the firmware: at least the chosen level, and never less
        /// than the factory table 1, 2, … 10, or than 1, 2, … 8, 8, 8 with the cap. The firmware therefore still speeds the
        /// fans up by itself when the PC gets hot, even if this program stops working.
        /// </summary>
        public static byte[] For(int level, bool capped = false)
        {
            int highest = capped ? CapLevel : Levels;
            if (level < 1 || level > highest) throw new ArgumentOutOfRangeException(nameof(level));
            return Enumerable.Range(1, Levels).Select(step => (byte)Math.Min(highest, Math.Max(step, level))).ToArray();
        }

        /// <summary>
        /// The 64 bytes of Fan_Set_Table: mode 1, sensor 0, length 0 (32 bits), then ten 16-bit levels.
        /// The firmware does not check them, and a value above 10 switches a Legion Pro 5 16ARX8 off at once.
        /// </summary>
        public static byte[] Bytes(byte[] levels)
        {
            if (levels.Length != Levels || levels.Where((level, i) => level < Math.Min(i + 1, CapLevel) || level > Levels).Any())
                throw new ArgumentException("Table de ventilation refusée : " + string.Join(", ", levels));
            var bytes = new byte[64];
            bytes[0] = 1;
            for (int i = 0; i < Levels; i++) bytes[6 + 2 * i] = levels[i];
            return bytes;
        }
    }

    internal enum TargetState
    {
        Off,
        /// <summary>Being applied for the first minute, or optimised. Found at startup, it means that the PC stopped meanwhile.</summary>
        Trying,
        On,
    }

    /// <summary>The settings of "Perso" outside the games that have their own, and its state, kept in a small text file.</summary>
    internal sealed class TargetFile
    {
        private readonly string _path;
        private Target _target = new Target { Copied = PowerMode.Balanced, FanLevel = 6 }.Checked();

        public TargetState State;

        /// <summary>The history only shows the game being played.</summary>
        public bool OnlyRunning;

        /// <summary>The result of the history in use: its date, in ticks; 0 for none.</summary>
        public long InUse;

        public Target Target
        {
            get => _target;
            set => _target = value.Checked();
        }

        public TargetFile(string path)
        {
            _path = path;
            var values = new Dictionary<string, string>();
            try
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    var parts = line.Split('=');
                    if (parts.Length == 2) values[parts[0]] = parts[1];
                }
            }
            catch (IOException) { } // first start
            // The names of version 1.4. Up to that version, the other modes could also have a fan speed.
            if (values.TryGetValue("fan.Custom", out string text) && int.TryParse(text, out int level)) _target.FanLevel = level;
            if (values.TryGetValue("copied", out text) && Enum.TryParse(text, out PowerMode copied)) _target.Copied = copied;
            if (values.TryGetValue("gpu-mhz", out text) && int.TryParse(text, out int mhz)) _target.GpuMhz = mhz;
            _target.Capped = values.TryGetValue("capped", out text) && text == "1";
            if (values.TryGetValue("max-celsius", out text) && int.TryParse(text, out int celsius)) _target.MaxCelsius = celsius;
            _target.LimitsHeat = values.TryGetValue("limits-heat", out text) && text == "1";
            if (values.TryGetValue("in-use", out text)) long.TryParse(text, out InUse);
            OnlyRunning = values.TryGetValue("only-running", out text) && text == "1";
            var power = new Dictionary<PowerLimit, int>();
            foreach (var limit in PowerPlan.Adjustable)
                if (values.TryGetValue("power." + limit, out text) && int.TryParse(text, out int value)) power[limit] = value;
            if (power.Count > 0) _target.Power = power;
            _target = _target.Checked();
            if (values.TryGetValue("state", out text)) Enum.TryParse(text, out State);
            if (values.TryGetValue("mode", out text) && text != nameof(PowerMode.Custom)) State = TargetState.Off;
        }

        public void Save()
        {
            string text = string.Format(CultureInfo.InvariantCulture, "mode=Custom\r\nstate={0}\r\nfan.Custom={1}\r\ncopied={2}\r\ngpu-mhz={3}\r\ncapped={4}\r\nmax-celsius={5}\r\nlimits-heat={6}\r\nonly-running={7}\r\nin-use={8}\r\n",
                State, _target.FanLevel, _target.Copied, _target.GpuMhz, _target.Capped ? 1 : 0, _target.MaxCelsius, _target.LimitsHeat ? 1 : 0, OnlyRunning ? 1 : 0, InUse);
            if (_target.Power != null) text += string.Concat(_target.Power.Select(p => string.Format(CultureInfo.InvariantCulture, "power.{0}={1}\r\n", p.Key, p.Value)));
            // Written through to the disk: "Trying" must survive a sudden power off.
            using (var stream = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(true);
            }
        }
    }
}
