using System;
using System.IO;

namespace LenovoPowerSwitch
{
    internal interface IFrameLimit
    {
        /// <summary>The limit of the graphics driver for every game; 0 for none.</summary>
        /// <exception cref="InvalidOperationException">There is no NVIDIA driver, or it refuses.</exception>
        int Read();
        void Write(int fps);
    }

    internal enum LimitState
    {
        /// <summary>Not seen in a game yet.</summary>
        Unknown,
        Held,
        /// <summary>The game was started before the limit: the graphics card is slowed down instead.</summary>
        Governed,
        /// <summary>The game goes faster, even with the slowest card.</summary>
        Ignored,
        /// <summary>The limit was lifted or raised, but the game still seems to follow the one it was started with.</summary>
        StillThere,
    }

    /// <summary>What the window shows about the limit.</summary>
    internal struct LimitStatus
    {
        public bool Available, On;
        public int Fps;
        public LimitState State;
        /// <summary>For Governed: the highest frequency of the graphics card.</summary>
        public int Mhz;
        /// <summary>For StillThere: the limit that the game keeps.</summary>
        public int Old;
    }

    /// <summary>
    /// The highest FPS for every game, kept by the NVIDIA driver itself: nothing is added to the games. A game only
    /// reads it when it starts (NVIDIA Driver Settings Programming Guide): FpsGovernor takes care of the others. The driver
    /// keeps it after the end of this program. A small file remembers the number while it is off, and that it is lifted for a while.
    /// Use from one thread only.
    /// </summary>
    internal sealed class FpsLimiter
    {
        public const int Lowest = 20, Highest = 500;

        private readonly IFrameLimit _driver;
        private readonly string _path;
        private readonly Func<DateTime> _now;
        private readonly Func<string, bool> _isOpen;
        private bool _available, _on, _own, _lifted;
        private readonly FpsGovernor _governor;
        private int _fps = 60, _close, _old, _closeToOld;
        private LimitState _state;
        private string _game;
        private DateTime _changed;

        /// <param name="card">Null when no game will be watched.</param>
        public FpsLimiter(IFrameLimit driver, IGpuMeter card, string path, Func<string, bool> isOpen, Func<DateTime> now)
        {
            _driver = driver;
            _path = path;
            _isOpen = isOpen;
            _now = now;
            _governor = new FpsGovernor(card, now);
            _changed = now();
            Load();
            Open();
        }

        /// <summary>To be called again while the driver is not available: it may not be ready when Windows starts.</summary>
        public void Open()
        {
            if (_available) return;
            try
            {
                int current = _driver.Read();
                _available = true;
                if (_on && _lifted) // the program was killed during "Optimiser"
                {
                    _driver.Write(_fps);
                    _lifted = false;
                    Save();
                }
                else if (current != (_on ? _fps : 0)) // changed meanwhile in the NVIDIA settings
                {
                    _on = current > 0;
                    _own = false;
                    if (_on) _fps = Checked(current);
                    else _lifted = false;
                }
            }
            catch (InvalidOperationException) { }
        }

        private static int Checked(int fps) => Math.Max(Lowest, Math.Min(Highest, fps));

        public LimitStatus Status => new LimitStatus { Available = _available, On = _on, Fps = _fps, State = _state, Mhz = _governor.Mhz, Old = _old };

        public void Set(bool on, int fps)
        {
            fps = Checked(fps);
            if (!_lifted && (on || _on)) _driver.Write(on ? fps : 0);
            if (_state == LimitState.Held) _old = _fps; // the game in front was started with it
            if (on && fps <= _old) _old = 0; // the card can be slowed down, but not the other way round
            if (!on) _governor.Release();
            _on = on;
            _own = on;
            _fps = fps;
            _lifted &= on;
            Restart();
            Save();
        }

        /// <summary>"Optimiser" looks for the most FPS: a limit would hide the effect of each setting.</summary>
        public void Lift(bool lift)
        {
            lift &= _on;
            if (lift == _lifted) return;
            if (lift)
            {
                _lifted = true;
                Save(); // before: it must survive a crash
                _driver.Write(0);
                _governor.Release();
                _old = _fps;
            }
            else
            {
                _old = 0;
                _driver.Write(_fps);
                _lifted = false;
                Save();
            }
            Restart();
        }

        /// <summary>For the end of the program: takes away what it has set.</summary>
        public void Remove()
        {
            if (_on && _own) Set(false, _fps);
        }

        private void Restart()
        {
            _state = LimitState.Unknown;
            _close = _closeToOld = 0;
            _changed = _now();
        }

        /// <summary>The end of the program: the card is free again.</summary>
        public void Close()
        {
            Lift(false);
            _governor.Release();
        }

        /// <summary>A game is in front, with a limit: its FPS are needed every second.</summary>
        public bool Follows { get; private set; }

        /// <summary>The FPS of the game are needed, to know whether it follows the limit.</summary>
        public bool Watches => _available && (_on || _old > 0);

        /// <summary>To be called after each reading of the game in front.</summary>
        public void Add(GameReading game)
        {
            Follows = Watches && game.Name != null && game.Fps >= 5;
            if (!Watches) return;
            if (_on && !_lifted) _governor.Add(game, _fps, _isOpen);
            if (!Follows)
            {
                if (_game == null || _isOpen(_game)) return;
                _game = null;
                if (!_lifted) _old = 0;
                Restart();
                return;
            }
            if (game.Name != _game)
            {
                if (_game != null && !_lifted) _old = 0;
                _game = game.Name;
                Restart();
            }
            if (_governor.Mhz > 0 || _governor.Powerless)
            {
                _close = _closeToOld = 0;
                _state = _governor.Powerless ? LimitState.Ignored : LimitState.Governed;
                return;
            }
            if (_state == LimitState.Governed || _state == LimitState.Ignored) _state = LimitState.Unknown;
            if ((_now() - _changed).TotalSeconds < 5) return; // the FPS are an average
            _close = _on && !_lifted && Math.Abs(game.Fps - _fps) <= 1.5 ? _close + 1 : 0;
            _closeToOld = _old > 0 && Math.Abs(game.Fps - _old) <= 1.5 ? _closeToOld + 1 : 0;
            if (_closeToOld >= 15) _state = LimitState.StillThere;
            else if (_close >= 4) _state = LimitState.Held;
            else if (_closeToOld == 0 && _state == LimitState.StillThere) _state = LimitState.Unknown;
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
                }
            }
            catch (IOException) { } // never used
        }

        private void Save() => File.WriteAllText(_path, "on=" + (_on ? 1 : 0) + "\r\nfps=" + _fps + "\r\nown=" + (_own ? 1 : 0) + "\r\nlifted=" + (_lifted ? 1 : 0) + "\r\n");
    }
}
