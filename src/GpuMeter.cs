using System;
using System.Runtime.InteropServices;

namespace LenovoPowerSwitch
{
    internal interface IGpuMeter
    {
        /// <summary>Power used by the graphics card, in watts; null when unknown.</summary>
        int? ReadWatts();
        /// <summary>To be called while the card has nothing to do: asking keeps it awake.</summary>
        void Rest();
    }

    /// <summary>The power measured by the NVIDIA driver (NVML). Without that driver, nothing is measured.</summary>
    internal sealed class GpuMeter : IGpuMeter, IDisposable
    {
        private bool _open, _missing;
        private IntPtr _card;

        public int? ReadWatts()
        {
            if (_missing) return null;
            try
            {
                if (!_open)
                {
                    if (nvmlInit_v2() != 0) return null;
                    _open = true;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out _card) != 0)
                    {
                        Rest();
                        return null;
                    }
                }
                if (nvmlDeviceGetPowerUsage(_card, out uint milliwatts) == 0) return milliwatts < 400000 ? (int)Math.Round(milliwatts / 1000.0) : (int?)null;
                Rest(); // for example after a driver update
                return null;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException)
            {
                _missing = true;
                return null;
            }
        }

        public void Rest()
        {
            if (_open) nvmlShutdown();
            _open = false;
        }

        public void Dispose() => Rest();

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlShutdown();

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr card);

        [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int nvmlDeviceGetPowerUsage(IntPtr card, out uint milliwatts);
    }
}
