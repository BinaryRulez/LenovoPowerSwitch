using System;
using System.Linq;
using System.Management;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// Lenovo gaming laptops (Legion, LOQ, IdeaPad Gaming) through WMI, the interface behind Fn+Q and Lenovo Vantage.
    /// Needs administrator rights. Use from one thread only.
    /// </summary>
    internal sealed class Firmware : IDisposable
    {
        // Checked on a Legion Pro 5 16ARX8, where GetCPUTemp and GetGPUTemp always answer 0. Older models only have those two.
        private const uint CpuTemperature = 0x05040000, GpuTemperature = 0x05050000;

        private readonly ManagementObject _gameZone, _other;

        /// <exception cref="InvalidOperationException">This PC has no such interface.</exception>
        public Firmware()
        {
            _gameZone = Find("LENOVO_GAMEZONE_DATA", out string error);
            if (_gameZone == null) throw new InvalidOperationException("Ce PC ne donne pas accès aux modes Lenovo. " + error);
            _other = Find("LENOVO_OTHER_METHOD", out _);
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

        public void WriteMode(PowerMode mode)
        {
            using (var input = _gameZone.GetMethodParameters("SetSmartFanMode"))
            {
                input["Data"] = (uint)mode;
                using (_gameZone.InvokeMethod("SetSmartFanMode", input, null)) { }
            }
        }

        public int? ReadCpuTemperature() => ReadFeature(CpuTemperature) ?? ReadOldTemperature("GetCPUTemp");

        public int? ReadGpuTemperature() => ReadFeature(GpuTemperature) ?? ReadOldTemperature("GetGPUTemp");

        private int? ReadFeature(uint id)
        {
            if (_other == null) return null;
            try
            {
                using (var input = _other.GetMethodParameters("GetFeatureValue"))
                {
                    input["IDs"] = id;
                    using (var answer = _other.InvokeMethod("GetFeatureValue", input, null)) return Plausible(answer["Value"]);
                }
            }
            catch (Exception ex) when (IsWmiError(ex)) { return null; } // not supported by this model
        }

        private int? ReadOldTemperature(string method)
        {
            try
            {
                using (var answer = _gameZone.InvokeMethod(method, null, null)) return Plausible(answer["Data"]);
            }
            catch (Exception ex) when (IsWmiError(ex)) { return null; }
        }

        private static int? Plausible(object value)
        {
            long degrees = Convert.ToInt64(value);
            return degrees > 0 && degrees < 130 ? (int)degrees : (int?)null;
        }

        public void Dispose()
        {
            _gameZone?.Dispose();
            _other?.Dispose();
        }
    }
}
