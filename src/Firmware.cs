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
        /// <summary>The limits that the custom mode has on this PC; may be empty.</summary>
        IReadOnlyList<PowerRange> ReadPowerRanges();
        /// <summary>Followed in custom mode. In the others, "ECO Test" finds out.</summary>
        void WritePower(PowerLimit limit, int value);
        /// <summary>The value kept by the firmware; null when it does not say.</summary>
        int? ReadPower(PowerLimit limit);

        // For "ECO Test" only.

        /// <summary>The same as WritePower, with a mode in the identifier as in the tables of the firmware; Unknown = none.</summary>
        /// <returns>The error, null for none.</returns>
        string TryPower(PowerLimit limit, int value, PowerMode inIdentifier);
        int? ReadPower(PowerLimit limit, PowerMode inIdentifier);
        IReadOnlyList<FanCurve> ReadFanCurves();
        /// <summary>The ten levels in the PC now, as text.</summary>
        string ReadFanTable();
        /// <summary>Model and BIOS.</summary>
        string Describe();
    }

    /// <summary>The curve published by the PC for one mode and one sensor: speed of the fans from each temperature.</summary>
    internal sealed class FanCurve
    {
        public PowerMode Mode;
        /// <summary>4 = processor, 5 = graphics card, 1 = sensor near the processor.</summary>
        public int Sensor;
        public int[] Celsius, Rpm;

        public int At(int celsius)
        {
            int rpm = Rpm[0];
            for (int i = 0; i < Rpm.Length; i++) if (celsius >= Celsius[i]) rpm = Rpm[i];
            return rpm;
        }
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
            if (mode == PowerMode.Extreme || mode == PowerMode.Unknown || mode == PowerMode.EcoTest) throw new ArgumentOutOfRangeException(nameof(mode));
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
            foreach (var row in Rows("LENOVO_FAN_TABLE_DATA"))
                using (row)
                {
                    if (Convert.ToInt32(row["Mode"]) != (int)PowerMode.Custom || Convert.ToInt32(row["Fan_Id"]) != 1) continue;
                    var speeds = (row["FanTable_Data"] as ushort[])?.Select(rpm => (int)rpm).ToArray();
                    if (speeds?.Length == FanTable.Levels && speeds[0] > 0 && Enumerable.Range(1, FanTable.Levels - 1).All(i => speeds[i] > speeds[i - 1]))
                        return _ladder = speeds;
                }
            return null;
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

        private static uint Identifier(PowerLimit limit, PowerMode mode) => (uint)limit | (uint)mode << 8;

        public string TryPower(PowerLimit limit, int value, PowerMode inIdentifier)
        {
            var range = ReadPowerRanges().FirstOrDefault(r => r.Limit == limit);
            if (range == null || range.Snap(value) != value) return "hors plage";
            return WriteFeature(Identifier(limit, inIdentifier), (uint)value);
        }

        public int? ReadPower(PowerLimit limit, PowerMode inIdentifier)
        {
            long? value = ReadFeature(Identifier(limit, inIdentifier));
            return value >= 0 && value < 1000 ? (int)value : (int?)null;
        }

        public IReadOnlyList<FanCurve> ReadFanCurves()
        {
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
            return curves;
        }

        public string ReadFanTable()
        {
            try
            {
                using (var fan = Find("LENOVO_FAN_METHOD", out string error))
                {
                    if (fan == null) return "illisible " + error;
                    using (var input = fan.GetMethodParameters("Fan_Get_Table"))
                    {
                        if (input != null) foreach (var property in input.Properties) if (!property.IsArray) input[property.Name] = 1;
                        using (var answer = fan.InvokeMethod("Fan_Get_Table", input, null))
                            return string.Join(" ; ", answer.Properties.Cast<PropertyData>().Where(p => p.Name != "ReturnValue")
                                .Select(p => p.Name + " = " + (p.Value is Array values ? string.Join(",", values.Cast<object>()) : Convert.ToString(p.Value))));
                    }
                }
            }
            catch (Exception ex) when (IsWmiError(ex) || ex is InvalidOperationException || ex is InvalidCastException || ex is NullReferenceException) { return "illisible : " + ex.Message; }
        }

        public string Describe()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                return key?.GetValue("SystemProductName") + ", BIOS " + key?.GetValue("BIOSVersion");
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

        private string WriteFeature(uint id, uint value)
        {
            if (_other == null) return "interface absente";
            try
            {
                using (var input = _other.GetMethodParameters("SetFeatureValue"))
                {
                    input["IDs"] = id;
                    input["value"] = value;
                    using (_other.InvokeMethod("SetFeatureValue", input, null)) { }
                }
                return null;
            }
            catch (Exception ex) when (IsWmiError(ex)) { return ex.Message; } // not on this model: the custom mode keeps its own limit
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
