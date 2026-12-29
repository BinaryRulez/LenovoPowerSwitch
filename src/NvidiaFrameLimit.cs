using System;
using System.Runtime.InteropServices;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// "Max Frame Rate" of the global settings of the NVIDIA driver, the one of the NVIDIA Control Panel, through NVAPI.
    /// Identifiers and structure: https://github.com/NVIDIA/nvapi.
    /// </summary>
    internal sealed class NvidiaFrameLimit : IFrameLimit
    {
        private const uint FrameLimit = 0x10835002;
        private const int SettingNotFound = -160;

        // NVDRS_SETTING_V1: version, name (2048 characters), id, type, location, two flags, then the predefined value and the
        // current one, each as large as its largest kind (4 + 4096 bytes).
        private const int IdAt = 4 + 4096, TypeAt = IdAt + 4, ValueAt = IdAt + 20 + 4100, Size = ValueAt + 4100;

        public int Read()
        {
            int fps = 0;
            WithProfile((session, profile, setting) =>
            {
                int answer = Get<GetSetting>(0x73bf8338)(session, profile, FrameLimit, setting);
                if (answer == SettingNotFound) return;
                Check(answer);
                fps = Marshal.ReadInt32(setting, ValueAt);
            });
            return fps;
        }

        public void Write(int fps) => WithProfile((session, profile, setting) =>
        {
            Marshal.WriteInt32(setting, IdAt, unchecked((int)FrameLimit));
            Marshal.WriteInt32(setting, TypeAt, 0); // a 32-bit number
            Marshal.WriteInt32(setting, ValueAt, fps);
            Check(Get<SetSetting>(0x577dd202)(session, profile, setting));
            Check(Get<WithSession>(0xfcbc7e14)(session)); // save
        });

        private static void WithProfile(Action<IntPtr, IntPtr, IntPtr> action)
        {
            try
            {
                Check(Get<NoArgument>(0x0150e828)()); // initialise
                try
                {
                    Check(Get<CreateSession>(0x0694d52e)(out var session));
                    IntPtr setting = Marshal.AllocHGlobal(Size);
                    try
                    {
                        Marshal.Copy(new byte[Size], 0, setting, Size);
                        Marshal.WriteInt32(setting, Size | 1 << 16);
                        Check(Get<WithSession>(0x375dbd6b)(session)); // load
                        Check(Get<GetProfile>(0x617bff9f)(session, out var profile)); // the global one in use
                        action(session, profile, setting);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(setting);
                        Get<WithSession>(0xdad9cff8)(session); // destroy
                    }
                }
                finally { Get<NoArgument>(0xd22bdd7e)(); } // unload
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException)
            {
                throw new InvalidOperationException("Le pilote NVIDIA est introuvable.", ex);
            }
        }

        private static void Check(int answer)
        {
            if (answer != 0) throw new InvalidOperationException("Le pilote NVIDIA refuse la limite de FPS (code " + answer + ").");
        }

        private static T Get<T>(uint id) where T : Delegate
        {
            IntPtr function = nvapi_QueryInterface(id);
            if (function == IntPtr.Zero) throw new InvalidOperationException("Ce pilote NVIDIA ne permet pas de limiter les FPS.");
            return Marshal.GetDelegateForFunctionPointer<T>(function);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NoArgument();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CreateSession(out IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int WithSession(IntPtr session);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetProfile(IntPtr session, out IntPtr profile);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetSetting(IntPtr session, IntPtr profile, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetSetting(IntPtr session, IntPtr profile, uint id, IntPtr setting);

        [DllImport("nvapi64.dll", CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr nvapi_QueryInterface(uint id);
    }
}
