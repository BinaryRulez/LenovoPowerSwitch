using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;

namespace LenovoPowerSwitch
{
    /// <summary>What could limit the FPS besides the firmware: the screen, the NVIDIA driver, Lenovo Vantage.</summary>
    internal interface ISurroundings
    {
        /// <summary>Refresh rate of the main screen; 0 when unknown.</summary>
        int ReadHz();
        /// <summary>Settings of the driver and of Windows, by name.</summary>
        Dictionary<string, string> Snapshot();
        /// <summary>Names of the Lenovo programs that run now.</summary>
        string[] LenovoPrograms();
        /// <summary>Stops the services of Lenovo Vantage and Legion Zone.</summary>
        /// <returns>The ones stopped.</returns>
        string[] PauseLenovo();
        /// <summary>Starts them again; "afterCrash" when the ones stopped are no longer known.</summary>
        void ResumeLenovo(bool afterCrash);
    }

    internal sealed class Surroundings : ISurroundings
    {
        private static readonly string[] Services = { "ImControllerService", "LenovoVantageService", "LZService" };
        private readonly List<string> _paused = new List<string>();

        public int ReadHz()
        {
            var mode = NewMode();
            return EnumDisplaySettings(null, -1, ref mode) ? mode.Frequency : 0;
        }

        public Dictionary<string, string> Snapshot()
        {
            var values = new Dictionary<string, string> { ["écran Hz"] = ReadHz().ToString() };
            AddDriver(values);
            Add(values, Registry.CurrentUser, @"Software\NVIDIA Corporation\Global", 5);
            Add(values, Registry.LocalMachine, @"SOFTWARE\NVIDIA Corporation\Global", 5);
            Add(values, Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\nvlddmkm", 3);
            Add(values, Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", 1);
            Add(values, Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes", 0);
            Add(values, Registry.LocalMachine, @"SOFTWARE\Lenovo", 4);
            string profiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"NVIDIA Corporation\Drs");
            if (Directory.Exists(profiles))
                foreach (string file in Directory.GetFiles(profiles)) values["profils NVIDIA, " + Path.GetFileName(file)] = File.GetLastWriteTimeUtc(file).ToString("HH:mm:ss");
            return values;
        }

        private static void AddDriver(Dictionary<string, string> values)
        {
            try
            {
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"), "-q") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var process = Process.Start(info))
                {
                    string section = "";
                    foreach (string line in process.StandardOutput.ReadToEnd().Split('\n'))
                    {
                        int colon = line.IndexOf(" : ");
                        if (colon < 0) section = line.Trim();
                        else if (section != "Processes") values["nvidia-smi, " + section + ", " + line.Substring(0, colon).Trim()] = line.Substring(colon + 3).Trim();
                    }
                    process.WaitForExit(3000);
                }
            }
            catch (Win32Exception) { } // no NVIDIA driver
        }

        private static void Add(Dictionary<string, string> values, RegistryKey root, string path, int depth)
        {
            try
            {
                using (var key = root.OpenSubKey(path))
                {
                    if (key == null) return;
                    foreach (string name in key.GetValueNames())
                    {
                        object value = key.GetValue(name);
                        string text = value is byte[] bytes ? BitConverter.ToString(bytes.Take(64).ToArray()) : value is string[] lines ? string.Join("|", lines) : Convert.ToString(value);
                        values[path.Substring(path.IndexOf('\\') + 1) + "\\" + name] = text;
                    }
                    if (depth > 0) foreach (string child in key.GetSubKeyNames()) Add(values, root, path + "\\" + child, depth - 1);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException) { } // reserved to Windows
        }

        public string[] LenovoPrograms()
        {
            var names = new List<string>();
            foreach (var process in Process.GetProcesses())
                using (process)
                    if (new[] { "Lenovo", "Legion", "LITS", "LZ", "Fn", "Vantage" }.Any(start => process.ProcessName.StartsWith(start, StringComparison.OrdinalIgnoreCase))) names.Add(process.ProcessName);
            names.Remove("LenovoPowerSwitch");
            return names.Distinct().OrderBy(n => n).ToArray();
        }

        private static bool IsServiceError(Exception ex) => ex is InvalidOperationException || ex is System.ServiceProcess.TimeoutException || ex is Win32Exception;

        public string[] PauseLenovo()
        {
            foreach (string name in Services)
                try
                {
                    using (var service = new ServiceController(name))
                    {
                        if (service.Status != ServiceControllerStatus.Running || !service.CanStop) continue;
                        service.Stop();
                        _paused.Add(name);
                        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                    }
                }
                catch (Exception ex) when (IsServiceError(ex)) { } // absent, or protected
            return _paused.ToArray();
        }

        public void ResumeLenovo(bool afterCrash)
        {
            foreach (string name in afterCrash ? Services : _paused.ToArray())
                try
                {
                    using (var service = new ServiceController(name))
                    {
                        if (afterCrash && service.StartType != ServiceStartMode.Automatic || service.Status == ServiceControllerStatus.Running) continue;
                        if (service.Status == ServiceControllerStatus.StopPending) service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                        service.Start();
                    }
                }
                catch (Exception ex) when (IsServiceError(ex)) { } // absent, or disabled by the user
            _paused.Clear();
        }

        private static DisplayMode NewMode() => new DisplayMode { Size = (short)Marshal.SizeOf(typeof(DisplayMode)) };

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields, X, Y, Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TrueType, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
            public short LogPixels;
            public int BitsPerPixel, Width, Height, Flags, Frequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode settings);
    }
}
