using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// The limit of RTSS (RivaTuner Statistics Server), the limiter of MSI Afterburner. It acts at once in a running game,
    /// and lets the graphics card rest between two images. RTSS does it by loading its own library into the games.
    /// Its global profile is changed through the functions it offers to other programs, as in its SDK.
    /// </summary>
    internal sealed class RtssFrameLimit : IFrameLimit
    {
        private const int LimiterDisabled = 4;

        private IntPtr _library;

        /// <summary>The program, or null. Only from Program Files: with administrator rights, nothing that others can replace may be loaded.</summary>
        private static string Folder
        {
            get
            {
                string found = null;
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (var key = root.OpenSubKey(@"Software\Unwinder\RTSS"))
                    found = key?.GetValue("InstallDir") as string ?? key?.GetValue("InstallPath") as string;
                if (found != null && found.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) found = Path.GetDirectoryName(found);
                var safe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.Select(Environment.GetFolderPath).Where(f => f != "").ToArray();
                return new[] { found, Path.Combine(safe[0], "RivaTuner Statistics Server") }.Where(f => !string.IsNullOrEmpty(f)).Select(Path.GetFullPath)
                    .FirstOrDefault(f => safe.Any(s => f.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase)) && File.Exists(Path.Combine(f, "RTSS.exe")) && File.Exists(Path.Combine(f, "RTSSHooks64.dll")));
            }
        }

        public bool IsRunning
        {
            get
            {
                var found = Process.GetProcessesByName("RTSS");
                foreach (var process in found) process.Dispose();
                return found.Length > 0;
            }
        }

        public void Run()
        {
            string folder = Folder;
            if (folder == null || IsRunning) return;
            Process.Start(new ProcessStartInfo(Path.Combine(folder, "RTSS.exe")) { WorkingDirectory = folder, WindowStyle = ProcessWindowStyle.Minimized })?.Dispose();
        }

        public int Read()
        {
            Open();
            Get<OnProfile>("LoadProfile")("");
            var value = new byte[4];
            Check(Get<OnProperty>("GetProfileProperty")("FramerateLimit", value, 4));
            return BitConverter.ToInt32(value, 0);
        }

        public void Write(int fps)
        {
            Open();
            Get<OnProfile>("LoadProfile")(""); // the global one, for every game
            var set = Get<OnProperty>("SetProfileProperty");
            Check(set("FramerateLimit", BitConverter.GetBytes(fps), 4));
            set("FramerateLimitDenominator", BitConverter.GetBytes(1), 4); // unknown to old versions
            Get<OnProfile>("SaveProfile")("");
            Get<NoArgument>("UpdateProfiles")(); // the running games follow
            if (fps > 0 && GetProcAddress(_library, "SetFlags") != IntPtr.Zero) Get<OnFlags>("SetFlags")(~LimiterDisabled, 0);
        }

        private void Open()
        {
            if (_library != IntPtr.Zero) return;
            string folder = Folder;
            if (folder == null) throw new InvalidOperationException("RTSS n'est pas installé.");
            const uint OwnFolderAndSystem = 0x100 | 0x800;
            _library = LoadLibraryEx(Path.Combine(folder, "RTSSHooks64.dll"), IntPtr.Zero, OwnFolderAndSystem);
            if (_library == IntPtr.Zero) throw new InvalidOperationException("RTSS ne répond pas (code " + Marshal.GetLastWin32Error() + ").");
        }

        private static void Check(bool done)
        {
            if (!done) throw new InvalidOperationException("RTSS refuse la limite de FPS. Installe sa dernière version.");
        }

        private T Get<T>(string name) where T : Delegate
        {
            IntPtr function = GetProcAddress(_library, name);
            if (function == IntPtr.Zero) throw new InvalidOperationException("Cette version de RTSS est trop ancienne. Installe la dernière.");
            return Marshal.GetDelegateForFunctionPointer<T>(function);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void NoArgument();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate void OnProfile(string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate bool OnProperty(string name, [In, Out] byte[] value, int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OnFlags(int keep, int change);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr library, string name);
    }
}
