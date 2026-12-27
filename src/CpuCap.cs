using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace LenovoPowerSwitch
{
    internal interface ICpuCap
    {
        /// <param name="mhz">0 = no limit.</param>
        void Set(uint mhz);
        /// <summary>Puts back what the user had.</summary>
        void Restore();
    }

    /// <summary>
    /// The "maximum processor frequency" of the active Windows power plan, on mains power. Windows keeps it after a restart:
    /// the values from before are saved in a file first, and put back when the program stops or, after a crash, starts again.
    /// </summary>
    internal sealed class CpuCap : ICpuCap
    {
        private static Guid _processor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        private static readonly Guid Frequency = new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e100"),
            FrequencyFast = new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e101"); // second kind of cores, when there is one

        private readonly string _backup;

        public CpuCap(string backupFile) => _backup = backupFile;

        public void Set(uint mhz)
        {
            var plan = Active;
            if (Load(out var saved, out _, out _) && saved != plan) Restore(); // another plan was chosen meanwhile
            if (!File.Exists(_backup))
                File.WriteAllText(_backup, string.Format(CultureInfo.InvariantCulture, "{0};{1};{2}", plan, Read(plan, Frequency) ?? 0, Read(plan, FrequencyFast) ?? 0));
            Apply(plan, mhz, mhz);
        }

        public void Restore()
        {
            if (Load(out var plan, out uint mhz, out uint fast)) Apply(plan, mhz, fast);
            if (File.Exists(_backup)) File.Delete(_backup);
        }

        /// <summary>The limit in place in the active plan; 0 = none.</summary>
        public static uint Current => Read(Active, Frequency) ?? 0;

        private bool Load(out Guid plan, out uint mhz, out uint fast)
        {
            plan = Guid.Empty;
            mhz = fast = 0;
            if (!File.Exists(_backup)) return false;
            var parts = File.ReadAllText(_backup).Split(';');
            return parts.Length == 3 && Guid.TryParse(parts[0], out plan) && uint.TryParse(parts[1], out mhz) && uint.TryParse(parts[2], out fast);
        }

        private static void Apply(Guid plan, uint mhz, uint fast)
        {
            if (Read(plan, Frequency) == null) return; // the plan was deleted
            Check(PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref _processor, Frequency, mhz));
            if (Read(plan, FrequencyFast) != null) Check(PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref _processor, FrequencyFast, fast));
            if (plan == Active) Check(PowerSetActiveScheme(IntPtr.Zero, ref plan)); // takes effect now
        }

        private static Guid Active
        {
            get
            {
                Check(PowerGetActiveScheme(IntPtr.Zero, out IntPtr scheme));
                try { return (Guid)Marshal.PtrToStructure(scheme, typeof(Guid)); }
                finally { LocalFree(scheme); }
            }
        }

        private static uint? Read(Guid plan, Guid setting) =>
            PowerReadACValueIndex(IntPtr.Zero, ref plan, ref _processor, setting, out uint value) == 0 ? value : (uint?)null;

        private static void Check(uint error)
        {
            if (error != 0) throw new Win32Exception((int)error);
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, [MarshalAs(UnmanagedType.LPStruct)] Guid setting, out uint value);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, [MarshalAs(UnmanagedType.LPStruct)] Guid setting, uint value);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
