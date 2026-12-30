using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// Versions 1.10 to 1.12 limited the FPS; QuickFPS does it now. Takes away what they have left on the PC:
    /// nothing would show that limit any more.
    /// </summary>
    internal static class OldFpsLimit
    {
        private static readonly string Own = Path.Combine(Installer.Folder, "fps-limit.txt"),
            Successor = Path.Combine(Path.GetDirectoryName(Installer.Folder), "QuickFPS", "fps-limit.txt");

        public static void TakeAway() => TakeAway(Own, Successor, () => NvidiaFrameLimit.Write(0), ClearRtss);

        /// <param name="successor">Exists once QuickFPS has taken the limit of RTSS over: it is left alone.</param>
        internal static void TakeAway(string path, string successor, Action clearDriver, Action clearRtss)
        {
            if (!File.Exists(path)) return;
            string text = File.ReadAllText(path);
            if (text.Contains("on=1") && text.Contains("own=1")) // else it was off, or chosen by the user in RTSS or in the NVIDIA settings
            {
                if (!text.Contains("rtss=")) clearDriver(); // up to version 1.11
                else if (!File.Exists(successor)) clearRtss();
            }
            File.Delete(path); // not before: after a failure, the next start tries again
        }

        /// <summary>The global limit of RTSS, through the functions it offers to other programs.</summary>
        private static void ClearRtss()
        {
            string folder = RtssFolder();
            if (folder == null) return; // gone, and its limit with it
            const uint OwnFolderAndSystem = 0x100 | 0x800;
            IntPtr library = LoadLibraryEx(Path.Combine(folder, "RTSSHooks64.dll"), IntPtr.Zero, OwnFolderAndSystem);
            if (library == IntPtr.Zero) throw new InvalidOperationException("RTSS ne répond pas (code " + Marshal.GetLastWin32Error() + ").");
            Get<OnProfile>(library, "LoadProfile")("");
            if (!Get<OnProperty>(library, "SetProfileProperty")("FramerateLimit", new byte[4], 4)) throw new InvalidOperationException("RTSS garde sa limite de FPS.");
            Get<OnProfile>(library, "SaveProfile")("");
            Get<NoArgument>(library, "UpdateProfiles")();
        }

        /// <summary>Only from Program Files: with administrator rights, nothing that others can replace may be loaded.</summary>
        private static string RtssFolder()
        {
            string found;
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var key = root.OpenSubKey(@"Software\Unwinder\RTSS"))
                found = key?.GetValue("InstallDir") as string ?? key?.GetValue("InstallPath") as string;
            if (found != null && found.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) found = Path.GetDirectoryName(found);
            var safe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.Select(Environment.GetFolderPath).Where(f => f != "").ToArray();
            return new[] { found, Path.Combine(safe[0], "RivaTuner Statistics Server") }.Where(f => !string.IsNullOrEmpty(f)).Select(Path.GetFullPath)
                .FirstOrDefault(f => safe.Any(s => f.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase)) && File.Exists(Path.Combine(f, "RTSSHooks64.dll")));
        }

        private static T Get<T>(IntPtr library, string name) where T : Delegate
        {
            IntPtr function = GetProcAddress(library, name);
            if (function == IntPtr.Zero) throw new InvalidOperationException("Cette version de RTSS est trop ancienne.");
            return Marshal.GetDelegateForFunctionPointer<T>(function);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void NoArgument();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate void OnProfile(string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate bool OnProperty(string name, [In] byte[] value, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr library, string name);
    }
}
