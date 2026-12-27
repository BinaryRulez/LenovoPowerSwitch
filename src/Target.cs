using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>What the user asks for: a fan speed and a processor temperature.</summary>
    internal struct Target
    {
        public const int MinCelsius = 60, MaxCelsius = 95;

        /// <summary>1 to 10, the levels of the firmware.</summary>
        public int FanLevel;
        public int Celsius;

        public Target Checked() => new Target
        {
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

    /// <summary>The target and its state, kept in a small text file.</summary>
    internal sealed class TargetFile
    {
        private readonly string _path;

        public Target Target = new Target { FanLevel = 5, Celsius = 85 };
        public TargetState State;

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
            if (values.TryGetValue("fan", out string fan) && int.TryParse(fan, out int level)) Target.FanLevel = level;
            if (values.TryGetValue("celsius", out string max) && int.TryParse(max, out int celsius)) Target.Celsius = celsius;
            if (values.TryGetValue("state", out string state)) Enum.TryParse(state, out State);
            Target = Target.Checked();
        }

        public void Save()
        {
            string text = string.Format(CultureInfo.InvariantCulture, "fan={0}\r\ncelsius={1}\r\nstate={2}\r\n", Target.FanLevel, Target.Celsius, State);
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
