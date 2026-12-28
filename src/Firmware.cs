using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading;
using Microsoft.Win32;

namespace LenovoPowerSwitch
{
    internal interface IFirmware
    {
        PowerMode ReadMode();
        /// <summary>Returns once the mode is in place.</summary>
        /// <exception cref="InvalidOperationException">The PC kept its mode.</exception>
        void ChangeMode(PowerMode mode);
        /// <summary>Fan speed of each of the ten levels, in rpm. Null when the fan of this PC cannot be set.</summary>
        int[] ReadFanLadder();
        /// <summary>Only followed in custom mode.</summary>
        void WriteFanTable(byte[] levels);
        /// <summary>The ten levels in the PC now; null when it does not say.</summary>
        byte[] ReadFanTable();
        /// <summary>The temperatures at which the fans change speed.</summary>
        IReadOnlyList<FanCurve> ReadFanCurves();
        /// <summary>The limits that the custom mode has on this PC; may be empty.</summary>
        IReadOnlyList<PowerRange> ReadPowerRanges();
        /// <summary>Only followed in custom mode.</summary>
        void WritePower(PowerLimit limit, int value);
        /// <summary>The value kept by the firmware; null when it does not say.</summary>
        int? ReadPower(PowerLimit limit);
    }

    /// <summary>The curve published by the PC for one mode and one sensor: speed of the fans from each temperature.</summary>
    internal sealed class FanCurve
    {
        public PowerMode Mode;
        /// <summary>4 = processor, 5 = graphics card, 1 = sensor near the processor.</summary>
        public int Sensor;
        public int[] Celsius, Rpm;
    }

    /// <summary>
    /// Lenovo gaming laptops (Legion, LOQ, IdeaPad Gaming) through WMI, the interface behind Fn+Q and Lenovo Vantage.
    /// Needs administrator rights. Use from one thread only.
    /// </summary>
    internal sealed class Firmware : IFirmware, IDisposable
    {
        // Checked on a Legion Pro 5 16ARX8, where GetCPUTemp and GetGPUTemp always answer 0. Older models only have those two.
        private const uint CpuTemperature = 0x05040000, GpuTemperature = 0x05050000,
            CpuFan = 0x04030001, GpuFan = 0x04030002;

        private readonly ManagementObject _gameZone, _other;
        private int[] _ladder;
        private bool _ladderRead;
        private PowerRange[] _ranges;
        private IReadOnlyList<FanCurve> _curves;

        /// <exception cref="InvalidOperationException">This PC has no such interface.</exception>
        public Firmware()
        {
            _gameZone = Find("LENOVO_GAMEZONE_DATA", out string error);
            if (_gameZone == null) throw new InvalidOperationException("Ce PC ne donne pas accès aux modes Lenovo. " + error);
            _other = Find("LENOVO_OTHER_METHOD", out _);
        }

        /// <summary>
        /// The Legion Pro 5 and 7 of 2023 with an AMD processor (82WM, 82WS), the only ones whose fan table is known here:
        /// a table with the wrong meaning can switch the PC off.
        /// </summary>
        private static bool HasKnownFanTable
        {
            get
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    string model = key?.GetValue("SystemProductName") as string ?? "", bios = key?.GetValue("BIOSVersion") as string ?? "";
                    return (model.StartsWith("82WM") || model.StartsWith("82WS")) && bios.StartsWith("LPCN");
                }
            }
        }

        private static ManagementObject Find(string name, out string error)
        {
            error = "";
            try
            {
                using (var type = new ManagementClass(@"root\WMI", name, null))
                using (var instances = type.GetInstances())
                    return instances.Cast<ManagementObject>().FirstOrDefault();
            }
            catch (Exception ex) when (IsWmiError(ex))
            {
                error = ex.Message;
                return null;
            }
        }

        public static bool IsWmiError(Exception ex) =>
            ex is ManagementException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException;

        public PowerMode ReadMode()
        {
            using (var answer = _gameZone.InvokeMethod("GetSmartFanMode", null, null))
                return (PowerMode)Convert.ToInt32(answer["Data"]);
        }

        public void ChangeMode(PowerMode mode)
        {
            // "Extreme" cuts the power of a Legion Pro 5 16ARX8 at once.
            if (mode == PowerMode.Extreme || mode == PowerMode.Unknown) throw new ArgumentOutOfRangeException(nameof(mode));
            using (var input = _gameZone.GetMethodParameters("SetSmartFanMode"))
            {
                input["Data"] = (uint)mode;
                using (_gameZone.InvokeMethod("SetSmartFanMode", input, null)) { }
            }
            var clock = Stopwatch.StartNew();
            while (ReadMode() != mode)
            {
                if (clock.ElapsedMilliseconds > 1500) throw new InvalidOperationException("Le PC a gardé son mode actuel.");
                Thread.Sleep(100);
            }
        }

        public int[] ReadFanLadder()
        {
            if (_ladderRead) return _ladder;
            _ladderRead = true;
            if (!HasKnownFanTable) return null;
            // The two fans differ a little: the faster one is the one that is heard.
            int[] speeds = null;
            foreach (var curve in ReadFanCurves().Where(c => c.Mode == PowerMode.Custom && c.Rpm.Length == FanTable.Levels))
                speeds = speeds == null ? curve.Rpm : speeds.Zip(curve.Rpm, Math.Max).ToArray();
            if (speeds != null && speeds[0] > 0 && Enumerable.Range(1, FanTable.Levels - 1).All(i => speeds[i] > speeds[i - 1])) _ladder = speeds;
            return _ladder;
        }

        public void WriteFanTable(byte[] levels)
        {
            if (ReadFanLadder() == null) throw new InvalidOperationException("Ce PC ne permet pas de régler son ventilateur.");
            var bytes = FanTable.Bytes(levels); // checks every value
            using (var fan = Find("LENOVO_FAN_METHOD", out string error))
            {
                if (fan == null) throw new InvalidOperationException("Ce PC ne permet pas de régler son ventilateur. " + error);
                using (var input = fan.GetMethodParameters("Fan_Set_Table"))
                {
                    input["FanTable"] = bytes;
                    using (fan.InvokeMethod("Fan_Set_Table", input, null)) { }
                }
            }
        }

        public IReadOnlyList<PowerRange> ReadPowerRanges()
        {
            if (_ranges != null) return _ranges;
            // The identifiers of these tables have the mode in their second byte: 0x0202FF00 is GpuPower in custom mode.
            var ranges = new Dictionary<uint, PowerRange>();
            foreach (var row in Rows("LENOVO_CAPABILITY_DATA_01"))
                using (row)
                {
                    uint id = Convert.ToUInt32(row["IDs"]), limit = id & 0xFFFF0000;
                    if ((id & 0xFF) != 0 || !Enum.IsDefined(typeof(PowerLimit), limit)) continue;
                    if (!ranges.TryGetValue(limit, out var range)) ranges[limit] = range = new PowerRange { Limit = (PowerLimit)limit };
                    var mode = (PowerMode)(id >> 8 & 0xFF);
                    if (Array.IndexOf(PowerModes.All, mode) >= 0) range.Factory[mode] = Convert.ToInt32(row["DefaultValue"]);
                    if (mode != PowerMode.Custom) continue;
                    range.Min = Convert.ToInt32(row["MinValue"]);
                    range.Max = Convert.ToInt32(row["MaxValue"]);
                    range.Step = Convert.ToInt32(row["Step"]);
                }
            foreach (var row in Rows("LENOVO_DISCRETE_DATA"))
                using (row)
                {
                    uint id = Convert.ToUInt32(row["IDs"]);
                    if ((id & 0xFFFF) == (uint)PowerMode.Custom << 8 && ranges.TryGetValue(id & 0xFFFF0000, out var range))
                        range.Values = range.Values.Concat(new[] { Convert.ToInt32(row["Value"]) }).ToArray();
                }
            return _ranges = ranges.Values.Where(range => range.Max > range.Min && range.Min >= 0).ToArray();
        }

        public void WritePower(PowerLimit limit, int value)
        {
            var range = ReadPowerRanges().FirstOrDefault(r => r.Limit == limit);
            if (range == null || range.Snap(value) != value) throw new ArgumentOutOfRangeException(nameof(value), limit + " = " + value);
            WriteFeature((uint)limit, (uint)value);
        }

        public IReadOnlyList<FanCurve> ReadFanCurves()
        {
            if (_curves != null) return _curves;
            var curves = new List<FanCurve>();
            foreach (var row in Rows("LENOVO_FAN_TABLE_DATA"))
                using (row)
                {
                    var curve = new FanCurve
                    {
                        Mode = (PowerMode)Convert.ToInt32(row["Mode"]), Sensor = Convert.ToInt32(row["Sensor_ID"]),
                        Rpm = (row["FanTable_Data"] as ushort[])?.Select(v => (int)v).ToArray(), Celsius = (row["SensorTable_Data"] as ushort[])?.Select(v => (int)v).ToArray(),
                    };
                    if (curve.Rpm?.Length > 0 && curve.Rpm.Length == curve.Celsius?.Length) curves.Add(curve);
                }
            return _curves = curves;
        }

        public byte[] ReadFanTable()
        {
            using (var fan = Find("LENOVO_FAN_METHOD", out _))
            {
                if (fan == null) return null;
                try
                {
                    using (var input = fan.GetMethodParameters("Fan_Get_Table"))
                    {
                        if (input != null) foreach (var property in input.Properties) if (!property.IsArray) input[property.Name] = 1;
                        using (var answer = fan.InvokeMethod("Fan_Get_Table", input, null))
                        {
                            var levels = (answer["FanTable"] as Array)?.Cast<object>().Select(Convert.ToByte).Take(FanTable.Levels).ToArray();
                            return levels?.Length == FanTable.Levels ? levels : null;
                        }
                    }
                }
                catch (Exception ex) when (IsWmiError(ex) || ex is OverflowException || ex is InvalidOperationException) { return null; }
            }
        }

        public int? ReadPower(PowerLimit limit)
        {
            long? value = ReadFeature((uint)limit);
            return value >= 0 && value < 1000 ? (int)value : (int?)null;
        }

        private static IEnumerable<ManagementObject> Rows(string name)
        {
            using (var type = new ManagementClass(@"root\WMI", name, null))
            {
                ManagementObject[] rows;
                try { using (var instances = type.GetInstances()) rows = instances.Cast<ManagementObject>().ToArray(); }
                catch (Exception ex) when (IsWmiError(ex)) { yield break; }
                foreach (var row in rows) yield return row;
            }
        }

        public int? ReadCpuTemperature() => Plausible(ReadFeature(CpuTemperature), 130) ?? ReadOldTemperature("GetCPUTemp");

        public int? ReadGpuTemperature() => Plausible(ReadFeature(GpuTemperature), 130) ?? ReadOldTemperature("GetGPUTemp");

        public int? ReadCpuFan() => Plausible(ReadFeature(CpuFan), 10000);

        public int? ReadGpuFan() => Plausible(ReadFeature(GpuFan), 10000);

        private void WriteFeature(uint id, uint value)
        {
            if (_other == null) return;
            try
            {
                using (var input = _other.GetMethodParameters("SetFeatureValue"))
                {
                    input["IDs"] = id;
                    input["value"] = value;
                    using (_other.InvokeMethod("SetFeatureValue", input, null)) { }
                }
            }
            catch (Exception ex) when (IsWmiError(ex)) { } // not on this model: the custom mode keeps its own limit
        }

        private long? ReadFeature(uint id)
        {
            if (_other == null) return null;
            try
            {
                using (var input = _other.GetMethodParameters("GetFeatureValue"))
                {
                    input["IDs"] = id;
                    using (var answer = _other.InvokeMethod("GetFeatureValue", input, null)) return Convert.ToInt64(answer["Value"]);
                }
            }
            catch (Exception ex) when (IsWmiError(ex)) { return null; } // not supported by this model
        }

        private int? ReadOldTemperature(string method)
        {
            try
            {
                using (var answer = _gameZone.InvokeMethod(method, null, null)) return Plausible(Convert.ToInt64(answer["Data"]), 130);
            }
            catch (Exception ex) when (IsWmiError(ex)) { return null; }
        }

        private static int? Plausible(long? value, int below) => value > 0 && value < below ? (int)value : (int?)null;

        public void Dispose()
        {
            _gameZone?.Dispose();
            _other?.Dispose();
        }
    }
}
