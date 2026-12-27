using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LenovoPowerSwitch
{
    /// <summary>The program in front, and the images it shows.</summary>
    internal struct GameReading
    {
        /// <summary>For example witcher3.exe; null when it cannot be a game.</summary>
        public string Name;
        public double Fps;
    }

    internal interface IGameWatch
    {
        GameReading Read();
        /// <summary>The program is still open, in front or not.</summary>
        bool IsOpen(string name);
        /// <summary>Stops listening until the next Read.</summary>
        void Rest();
    }

    /// <summary>Reads the images per second as QuickFPS does: from Windows, without touching the game.</summary>
    internal sealed class GameWatch : IGameWatch, IDisposable
    {
        // They can show many images without being games.
        private static readonly HashSet<string> NotGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "dwm", "ApplicationFrameHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "Taskmgr",
            "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "msedgewebview2",
            "vlc", "mpv", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "PotPlayerMini", "PotPlayerMini64", "kodi", "Plex", "wmplayer",
            "Microsoft.Media.Player", "Video.UI", "Photos", "Microsoft.Photos", "Netflix",
            "POWERPNT", "WINWORD", "EXCEL", "Acrobat", "AcroRd32", "Photoshop", "Code", "devenv", "WindowsTerminal", "powershell", "claude",
            "Discord", "ms-teams", "Teams", "Zoom", "obs64", "mstsc", "vmware", "VirtualBoxVM", "parsecd",
            "steam", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "GalaxyClient", "RiotClientUx", "RiotClientServices",
            "Launcher", "LauncherPatcher", "SocialClubHelper", "REDlauncher", "wallpaper32", "wallpaper64",
            "LenovoPowerSwitch", "QuickFPS", "LenovoVantage",
        };

        private readonly FrameCounter _counter = new FrameCounter();
        private EtwSession _session;
        private int _process;
        private string _name;

        public GameReading Read()
        {
            if (_session?.IsRunning != true)
            {
                _session?.Dispose();
                _session = null;
                _counter.Clear();
                _session = new EtwSession(_counter);
            }
            _session.Flush();
            long now = DateTime.UtcNow.ToFileTimeUtc();
            _counter.Prune(now);
            GetWindowThreadProcessId(GetForegroundWindow(), out int process);
            if (process != _process)
            {
                _process = process;
                _name = NameOf(process);
            }
            if (_name == null || NotGames.Contains(Path.GetFileNameWithoutExtension(_name))) return default;
            return new GameReading { Name = _name, Fps = _counter.Read(process, now) };
        }

        public bool IsOpen(string name)
        {
            var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
            foreach (var process in found) process.Dispose();
            return found.Length > 0;
        }

        public void Rest()
        {
            _session?.Dispose();
            _session = null;
        }

        public void Dispose() => Rest();

        private static string NameOf(int process)
        {
            // The least intrusive right there is: enough for the path, accepted by anti-cheat programs.
            IntPtr handle = OpenProcess(0x1000, false, process);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(handle, 0, path, ref length) ? Path.GetFileName(path.ToString()).ToLowerInvariant() : null;
            }
            finally { CloseHandle(handle); }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr window, out int process);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(int access, bool inherit, int process);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
