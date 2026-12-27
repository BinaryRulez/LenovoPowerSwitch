using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    internal static class Native
    {
        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegisterWindowMessage(string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string className, string title);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool ChangeWindowMessageFilter(int message, int flag);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }

    /// <summary>
    /// Hidden window through which another copy of the exe asks the running one to show its window or to quit.
    /// The running one has administrator rights: Windows drops messages from normal programs unless they are allowed here.
    /// </summary>
    internal sealed class MessageWindow : NativeWindow, IDisposable
    {
        private const string Title = "LenovoPowerSwitch.Messages";
        private static readonly int ShowMessage = Native.RegisterWindowMessage("LenovoPowerSwitch.Show");
        private static readonly int QuitMessage = Native.RegisterWindowMessage("LenovoPowerSwitch.Quit");

        public event Action ShowRequested, QuitRequested;

        public MessageWindow()
        {
            const int Add = 1;
            Native.ChangeWindowMessageFilter(ShowMessage, Add);
            // Lets the tray icon come back when Explorer restarts, or starts after this program.
            Native.ChangeWindowMessageFilter(Native.RegisterWindowMessage("TaskbarCreated"), Add);
            CreateHandle(new CreateParams { Caption = Title });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == ShowMessage) ShowRequested?.Invoke();
            else if (m.Msg == QuitMessage) QuitRequested?.Invoke();
            else base.WndProc(ref m);
        }

        /// <returns>False when the program is not running.</returns>
        public static bool AskToShow()
        {
            Native.AllowSetForegroundWindow(-1);
            return Send(ShowMessage);
        }

        public static bool AskToQuit() => Send(QuitMessage);

        private static bool Send(int message)
        {
            IntPtr window = Native.FindWindow(null, Title);
            return window != IntPtr.Zero && Native.PostMessage(window, message, IntPtr.Zero, IntPtr.Zero);
        }

        public void Dispose() => DestroyHandle();
    }
}
