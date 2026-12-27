using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LenovoPowerSwitch
{
    internal interface ICpuClock
    {
        /// <summary>Since the previous call. Null when unknown.</summary>
        void Read(out double? mhz, out double? load);
    }

    /// <summary>Processor frequency and load, as in the Task Manager.</summary>
    internal sealed class CpuClock : ICpuClock, IDisposable
    {
        private readonly IntPtr _query, _performance, _time;

        public CpuClock()
        {
            // "English" counters: the names are the same whatever the Windows language.
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) return;
            PdhAddEnglishCounter(_query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _performance);
            PdhAddEnglishCounter(_query, @"\Processor Information(_Total)\% Processor Time", IntPtr.Zero, out _time);
            PdhCollectQueryData(_query);
        }

        public static int BaseMhz
        {
            get
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    return key?.GetValue("~MHz") as int? ?? 0;
            }
        }

        public void Read(out double? mhz, out double? load)
        {
            mhz = load = null;
            if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return;
            load = Value(_time);
            double? percent = Value(_performance);
            if (percent > 0 && BaseMhz > 0) mhz = percent * BaseMhz / 100;
        }

        private static double? Value(IntPtr counter)
        {
            const uint AsDouble = 0x200;
            return counter != IntPtr.Zero && PdhGetFormattedCounterValue(counter, AsDouble, IntPtr.Zero, out var value) == 0 && value.Status <= 1
                ? value.Number : (double?)null;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterValue
        {
            public uint Status;
            public double Number;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
        private static extern uint PdhOpenQuery(string source, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}
