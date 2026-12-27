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
        /// <summary>Gives the custom mode the power limits of one of the three modes, and tells the ones of the processor.</summary>
        void UsePowerOf(PowerMode mode, out int? sustainedWatts, out int? boostWatts);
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

        // Power limits, without their mode byte (0x0000MM00).
        private const uint Sustained = 0x01020000, Boost = 0x01010000;
        private static readonly uint[] PowerLimits =
        {
            Sustained, Boost, 0x01030000 /* peak */, 0x01060000 /* with the graphics card busy */, 0x01070000 /* boost time */,
            0x01050000 /* whole chip */, 0x01040000 /* temperature */,
            0x02010000, 0x02020000, 0x02030000, 0x02040000, 0x020B0000 // graphics card
        };

        private readonly ManagementObject _gameZone, _other;
        private int[] _ladder;
        private bool _ladderRead;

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

        public void UsePowerOf(PowerMode mode, out int? sustainedWatts, out int? boostWatts)
        {
            const uint Custom = 0xFF00;
            uint source = (uint)mode << 8;
            var limits = new Dictionary<uint, long[]>();
            foreach (var row in Rows("LENOVO_CAPABILITY_DATA_01"))
                using (row)
                    limits[Convert.ToUInt32(row["IDs"])] = new[] { Convert.ToInt64(row["DefaultValue"]), Convert.ToInt64(row["MinValue"]), Convert.ToInt64(row["MaxValue"]) };
            foreach (uint id in PowerLimits)
            {
                // The factory value of that mode, inside the range that the firmware gives for the custom mode.
                if (!limits.TryGetValue(id | source, out var factory) || !limits.TryGetValue(id | Custom, out var range)) continue;
                if (range[2] <= range[1] || factory[0] < 0 || factory[0] == 0 && id < 0x02000000) continue;
                WriteFeature(id, (uint)Math.Max(range[1], Math.Min(range[2], factory[0])));
            }
            sustainedWatts = Plausible(ReadFeature(Sustained), 300);
            boostWatts = Plausible(ReadFeature(Boost), 300);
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
