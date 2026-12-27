using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>What the user asks for: a fan speed, a processor temperature and, for "Perso", power limits.</summary>
    internal struct Target
    {
        public const int MinCelsius = 60, MaxCelsius = 95;

        /// <summary>The mode it is based on: its power limits are kept. Custom for "Perso".</summary>
        public PowerMode Mode;
        /// <summary>For "Perso": the factory mode it was copied from. It gives the limits that are not in Power.</summary>
        public PowerMode Copied;
        /// <summary>For "Perso": the limits chosen by the user, null for none. Never changed, only replaced.</summary>
        public IReadOnlyDictionary<PowerLimit, int> Power;
        /// <summary>1 to 10, the levels of the firmware.</summary>
        public int FanLevel;
        public int Celsius;

        /// <summary>The factory mode whose limits are used, and that is put back at the end.</summary>
        public PowerMode PowerSource => Mode == PowerMode.Custom ? Copied : Mode;

        public Target Checked() => new Target
        {
            Mode = Array.IndexOf(PowerModes.Targets, Mode) < 0 ? PowerMode.Performance : Mode,
            Copied = Array.IndexOf(PowerModes.All, Copied) < 0 ? PowerMode.Balanced : Copied,
            Power = Mode == PowerMode.Custom ? Power : null, // checked against the firmware by PowerPlan
            FanLevel = Math.Max(1, Math.Min(FanTable.Levels, FanLevel)),
            Celsius = Math.Max(MinCelsius, Math.Min(MaxCelsius, Celsius)),
        };
    }

    internal static class FanTable
    {
        public const int Levels = 10;

        /// <summary>
        /// The fan level for each of the ten temperature steps of the firmware: at least the chosen level, and never less
        /// than the factory table 1, 2, … 10. The firmware therefore still speeds the fans up by itself when the PC gets
        /// hot, even if this program stops working.
        /// </summary>
        public static byte[] For(int level)
        {
            if (level < 1 || level > Levels) throw new ArgumentOutOfRangeException(nameof(level));
            return Enumerable.Range(1, Levels).Select(step => (byte)Math.Max(step, level)).ToArray();
        }

        /// <summary>
        /// The 64 bytes of Fan_Set_Table: mode 1, sensor 0, length 0 (32 bits), then ten 16-bit levels.
        /// The firmware does not check them, and a value above 10 switches a Legion Pro 5 16ARX8 off at once.
        /// </summary>
        public static byte[] Bytes(byte[] levels)
        {
            if (levels.Length != Levels || levels.Where((level, i) => level < i + 1 || level > Levels).Any())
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
        /// <summary>Being applied for the first minute. Found at startup, it means that the PC stopped meanwhile.</summary>
        Trying,
        On,
    }

    /// <summary>The targets of the modes, the one in use and its state, kept in a small text file.</summary>
    internal sealed class TargetFile
    {
        private readonly string _path;

        private readonly Dictionary<PowerMode, Target> _targets = new[]
        {
            new Target { Mode = PowerMode.Eco, FanLevel = 3, Celsius = 75 },
            new Target { Mode = PowerMode.Balanced, FanLevel = 4, Celsius = 80 },
            new Target { Mode = PowerMode.Performance, FanLevel = 5, Celsius = 85 },
            new Target { Mode = PowerMode.Custom, Copied = PowerMode.Balanced, FanLevel = 4, Celsius = 80 },
        }.ToDictionary(t => t.Mode);
        private PowerMode _mode = PowerMode.Performance;

        public TargetState State;

        /// <summary>The target in use, or the last one. Setting it keeps the ones of the other modes.</summary>
        public Target Target
        {
            get => _targets[_mode];
            set
            {
                value = value.Checked();
                _mode = value.Mode;
                _targets[_mode] = value;
            }
        }

        public IEnumerable<Target> All => _targets.Values.ToArray();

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
            // Version 1.2.0 only had the performance mode, under these names.
            Load(values, PowerMode.Performance, "fan", "celsius");
            foreach (var mode in PowerModes.Targets) Load(values, mode, "fan." + mode, "celsius." + mode);
            LoadPower(values);
            _mode = values.TryGetValue("mode", out string name) && Enum.TryParse(name, out PowerMode used) && _targets.ContainsKey(used) ? used : PowerMode.Performance;
            if (values.TryGetValue("state", out string state)) Enum.TryParse(state, out State);
        }

        private void Load(Dictionary<string, string> values, PowerMode mode, string fan, string celsius)
        {
            if (values.TryGetValue(fan, out string text) && int.TryParse(text, out int level)
                && values.TryGetValue(celsius, out text) && int.TryParse(text, out int degrees))
                _targets[mode] = new Target { Mode = mode, FanLevel = level, Celsius = degrees }.Checked();
        }

        private void LoadPower(Dictionary<string, string> values)
        {
            var target = _targets[PowerMode.Custom];
            if (values.TryGetValue("copied", out string name) && Enum.TryParse(name, out PowerMode copied)) target.Copied = copied;
            var power = new Dictionary<PowerLimit, int>();
            foreach (var limit in PowerPlan.Adjustable)
                if (values.TryGetValue("power." + limit, out string text) && int.TryParse(text, out int value)) power[limit] = value;
            target.Power = power;
            _targets[PowerMode.Custom] = target.Checked();
        }

        public void Save()
        {
            string text = "mode=" + _mode + "\r\nstate=" + State + "\r\n" + string.Concat(_targets.Values.Select(t =>
                string.Format(CultureInfo.InvariantCulture, "fan.{0}={1}\r\ncelsius.{0}={2}\r\n", t.Mode, t.FanLevel, t.Celsius)));
            var custom = _targets[PowerMode.Custom];
            text += "copied=" + custom.Copied + "\r\n";
            if (custom.Power != null) text += string.Concat(custom.Power.Select(p => string.Format(CultureInfo.InvariantCulture, "power.{0}={1}\r\n", p.Key, p.Value)));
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
