using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LenovoPowerSwitch
{
    internal interface IGpuMeter
    {
        /// <summary>Power used by the graphics card, in watts; null when unknown.</summary>
        int? ReadWatts();
        /// <summary>Frequency of the graphics card, in MHz; null when unknown.</summary>
        int? ReadMhz();
        /// <summary>The highest frequency that the card can reach, in MHz; null when unknown.</summary>
        int? ReadHighestMhz();
        /// <param name="mhz">The highest frequency allowed; 0 = no limit.</param>
        /// <returns>False when the driver refuses.</returns>
        bool LimitMhz(int mhz);
        /// <summary>To be called while the card has nothing to do: asking keeps it awake.</summary>
        void Rest();
    }

    /// <summary>
    /// Power and frequency of the graphics card through the NVIDIA driver (NVML). Without that driver, nothing is measured.
    /// The driver keeps a frequency limit until Windows restarts: a file remembers that it must be removed after a crash.
    /// </summary>
    internal sealed class GpuMeter : IGpuMeter, IDisposable
    {
        private const int Lowest = 210;

        private readonly string _marker;
        private bool _open, _missing;
        private IntPtr _card;

        public GpuMeter(string marker) => _marker = marker;

        public int? ReadWatts() => Open() && Call(() => nvmlDeviceGetPowerUsage(_card, out _value) == 0) && _value < 400000 ? (int)Math.Round(_value / 1000.0) : (int?)null;

        public int? ReadMhz() => Open() && Call(() => nvmlDeviceGetClockInfo(_card, 0, out _value) == 0) && _value > 0 && _value < 5000 ? (int)_value : (int?)null;

        public int? ReadHighestMhz() => Open() && Call(() => nvmlDeviceGetMaxClockInfo(_card, 0, out _value) == 0) && _value > 0 && _value < 5000 ? (int)_value : (int?)null;

        private uint _value;

        public bool LimitMhz(int mhz)
        {
            if (mhz == 0) return Free();
            if (mhz < Lowest || !Open()) return false;
            File.WriteAllText(_marker, mhz.ToString()); // before: it must survive a crash
            if (Call(() => nvmlDeviceSetGpuLockedClocks(_card, Lowest, (uint)mhz) == 0)) return true;
            Free();
            return false;
        }

        /// <summary>Removes the limit, if this program has set one.</summary>
        public bool Free()
        {
            if (!File.Exists(_marker)) return true;
            if (!Open() || !Call(() => nvmlDeviceResetGpuLockedClocks(_card) == 0)) return false;
            File.Delete(_marker);
            return true;
        }

        private bool Open()
        {
            if (_open) return true;
            if (_missing) return false;
            if (!Call(() => nvmlInit_v2() == 0)) return false;
            _open = true;
            if (Call(() => nvmlDeviceGetHandleByIndex_v2(0, out _card) == 0)) return true;
            Rest();
            return false;
        }

        private bool Call(Func<bool> call)
        {
            try { return call(); }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException)
            {
                _missing |= !_open;
                return false;
            }
        }

        public void Rest()
        {
            if (_open) nvmlShutdown();
            _open = false;
        }

        public void Dispose()
        {
            Free();
            Rest();
        }

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlShutdown();

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr card);

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceGetPowerUsage(IntPtr card, out uint milliwatts);

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceGetClockInfo(IntPtr card, int type, out uint mhz);

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceGetMaxClockInfo(IntPtr card, int type, out uint mhz);

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceSetGpuLockedClocks(IntPtr card, uint lowest, uint highest);

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr card);
    }
}
