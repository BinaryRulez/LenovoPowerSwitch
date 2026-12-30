using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;

namespace LenovoPowerSwitch
{
    internal interface IFrameLimit
    {
        /// <summary>The limit for every game; 0 for none.</summary>
        /// <exception cref="InvalidOperationException">The limiter is not installed, or refuses.</exception>
        int Read();
        void Write(int fps);
        /// <summary>Without its program, the limiter does nothing.</summary>
        bool IsRunning { get; }
        void Run();
        /// <summary>Downloads and installs it, without any question. It takes a while.</summary>
        /// <remarks>Ends with a <see cref="WebException"/> when its site does not answer: worth trying again later.</remarks>
        Task Install();
    }

    internal enum LimitState
    {
        /// <summary>Not seen in a game yet.</summary>
        Unknown,
        Held,
        /// <summary>The game goes faster: the limiter does not act on it.</summary>
        Ignored,
        /// <summary>The program of the limiter was closed.</summary>
        Closed,
        Installing,
        /// <summary>Its site does not answer: the installation is tried again later.</summary>
        Waiting,
        /// <summary>The installation has failed. It is tried again too, but not as often.</summary>
        Failed,
    }

    /// <summary>What the window shows about the limit.</summary>
    internal struct LimitStatus
    {
        /// <summary>False: the limiter will be installed with the first limit.</summary>
        public bool Available;
        public bool On;
        public int Fps;
        public LimitState State;
    }

    /// <summary>
    /// The highest FPS for every game. A small file remembers the number while it is off, and that it is lifted for a while.
    /// Use from one thread only.
    /// </summary>
    internal sealed class FpsLimiter
    {
        public const int Lowest = 20, Highest = 500;
        private const int Repeats = 3;

        private readonly IFrameLimit _limiter;
        private readonly string _path;
        private readonly Func<DateTime> _now;
        private readonly Func<string, bool> _isOpen;
        private readonly DateTime _born;
        private bool _available, _on, _own, _lifted, _applied, _started, _running, _failed, _wanted;
        private Task _install;
        private int _fps = 60, _above, _close, _repeat;
        private LimitState _state;
        private string _game;
        private DateTime _changed, _looked, _tried;

        public FpsLimiter(IFrameLimit limiter, string path, Func<string, bool> isOpen, Func<DateTime> now)
        {
            _limiter = limiter;
            _path = path;
            _isOpen = isOpen;
            _now = now;
            _changed = _born = now();
            Load();
            Look();
            if (_available || !_on) return;
            if (_wanted) // clicked before, but its site did not answer yet
            {
                StartInstall();
                return;
            }
            _on = _lifted = false; // installing something takes a click
            Save();
        }

        /// <summary>Up to version 1.11, the limit was the one of the NVIDIA driver: it is taken away there.</summary>
        /// <param name="write">Changes the limit of the driver.</param>
        public static void LeaveDriver(string path, Action<int> write)
        {
            if (!File.Exists(path)) return;
            string text = File.ReadAllText(path);
            if (text.Contains("rtss=")) return;
            if (!text.Contains("own=1")) text = text.Replace("on=1", "on=0"); // chosen in the NVIDIA settings: it stays there
            else if (text.Contains("on=1")) write(0);
            File.WriteAllText(path, text + "rtss=0\r\n");
        }

        /// <summary>To be called from time to time: the limiter may be installed, or its program closed, at any time.</summary>
        public void Look()
        {
            _looked = _now();
            try
            {
                if (!_available)
                {
                    int current = _limiter.Read();
                    _available = true;
                    _wanted = false;
                    if (_on && (_lifted || !_applied)) // killed during "Optimiser", or just installed
                    {
                        _limiter.Write(_fps);
                        _lifted = false;
                        _applied = true;
                        Save();
                    }
                    else if (current != (_on ? _fps : 0)) // changed meanwhile in the limiter itself
                    {
                        _on = current > 0;
                        _own = false;
                        if (_on) _fps = Checked(current);
                        else _lifted = false;
                    }
                }
                bool running = _limiter.IsRunning;
                if (running && !_running) _repeat = Repeats; // it has just been started, here or elsewhere
                _running = running;
                if (_running && _repeat > 0)
                {
                    _repeat--;
                    if (_on && !_lifted && _install == null) _limiter.Write(_fps);
                }
                if (_install != null)
                {
                    _install = null;
                    if (_on) Run();
                    _started = _running = true; // until the next look
                    return;
                }
                // Afterburner or Windows may be starting it: only after a while, and once. The user may want it closed.
                if (!_on || _running || _started || (_now() - _born).TotalSeconds < 30) return;
                _started = true;
                Run();
            }
            catch (InvalidOperationException) { }
        }

        /// <summary>A limit set while its program starts does nothing in an open game: the next looks set it again.</summary>
        private void Run()
        {
            if (!_limiter.IsRunning) _repeat = Repeats;
            _limiter.Run();
        }

        private static int Checked(int fps) => Math.Max(Lowest, Math.Min(Highest, fps));

        public LimitStatus Status => new LimitStatus { Available = _available, On = _on, Fps = _fps, State =
            _install != null ? LimitState.Installing : _available || !_wanted ? _on && _started && !_running ? LimitState.Closed : _state : _failed ? LimitState.Failed : LimitState.Waiting };

        /// <summary>Why the installation has just failed; null otherwise. To be called often: it also sees its end.</summary>
        public string FollowInstall()
        {
            if (_install == null && _wanted && !_available && (_now() - _tried).TotalMinutes >= (_failed ? 60 : 5)) StartInstall();
            if (_install?.IsCompleted != true) return null;
            Look();
            if (_available) return null;
            if (_wanted && _install.Exception?.GetBaseException() is WebException)
            {
                _install = null;
                _failed = false;
                return null;
            }
            string reason = _install.Exception?.GetBaseException().Message ?? "RTSS reste introuvable après son installation.";
            _install = null;
            bool told = _failed;
            _failed = true;
            return told || !_wanted ? null : reason;
        }

        private void StartInstall()
        {
            _tried = _now();
            _install = _limiter.Install();
        }

        public void Set(bool on, int fps)
        {
            fps = Checked(fps);
            _failed = false;
            if (!_available) Look(); // installed by hand meanwhile
            if (!_available)
            {
                _on = _own = _wanted = on;
                _fps = fps;
                _applied = false; // it will be once the limiter is there
                Save();
                if (on && _install == null) StartInstall();
                return;
            }
            if (!_lifted && (on || _on)) _limiter.Write(on ? fps : 0);
            if (on)
            {
                _started = true;
                Run();
                _running = true; // until the next look
                _looked = _now();
            }
            _on = _own = on;
            _fps = fps;
            _lifted &= on;
            _applied = true;
            Restart();
            Save();
        }

        /// <summary>"Optimiser" looks for the most FPS: a limit would hide the effect of each setting.</summary>
        public void Lift(bool lift)
        {
            lift &= _on && _available;
            if (lift == _lifted) return;
            if (lift)
            {
                _lifted = true;
                Save(); // before: it must survive a crash
                _limiter.Write(0);
            }
            else
            {
                _limiter.Write(_fps);
                _lifted = false;
                Save();
            }
            Restart();
        }

        /// <summary>When the program is uninstalled: takes away what it has set.</summary>
        public void Remove()
        {
            if (_on && _own && _available) Set(false, _fps);
        }

        private void Restart()
        {
            _state = LimitState.Unknown;
            _above = _close = 0;
            _changed = _now();
        }

        /// <summary>The FPS of the game are needed, to know whether it follows the limit.</summary>
        public bool Watches => _available && _on && !_lifted;

        /// <summary>To be called after each reading of the game in front.</summary>
        public void Add(GameReading game)
        {
            if ((_now() - _looked).TotalSeconds >= 5) Look();
            if (!Watches) return;
            if (game.Name == null || game.Fps < 5)
            {
                if (_state != LimitState.Unknown && !_isOpen(_game)) Restart();
                return;
            }
            if (game.Name != _game)
            {
                _game = game.Name;
                Restart();
            }
            if ((_now() - _changed).TotalSeconds < 5) return; // the FPS are an average
            bool above = game.Fps > _fps * 1.05 + 1;
            _above = above ? _above + 1 : 0;
            _close = Math.Abs(game.Fps - _fps) <= 1.5 ? _close + 1 : 0;
            if (_above >= 4) _state = LimitState.Ignored;
            else if (_close >= 4) _state = LimitState.Held;
            else if (!above && _state == LimitState.Ignored) _state = LimitState.Unknown;
        }

        private void Load()
        {
            try
            {
                foreach (string line in File.ReadAllLines(_path))
                {
                    var parts = line.Split('=');
                    if (parts.Length != 2 || !int.TryParse(parts[1], out int value)) continue;
                    if (parts[0] == "on") _on = value == 1;
                    if (parts[0] == "fps") _fps = Checked(value);
                    if (parts[0] == "own") _own = value == 1;
                    if (parts[0] == "lifted") _lifted = value == 1;
                    if (parts[0] == "install") _wanted = value == 1;
                    if (parts[0] == "rtss") _applied = value == 1;
                }
            }
            catch (IOException) { } // never used
        }

        private void Save() => File.WriteAllText(_path, "on=" + (_on ? 1 : 0) + "\r\nfps=" + _fps + "\r\nown=" + (_own ? 1 : 0) + "\r\nlifted=" + (_lifted ? 1 : 0) + "\r\ninstall=" + (_wanted ? 1 : 0) + "\r\nrtss=" + (_applied ? 1 : 0) + "\r\n");
    }
}
