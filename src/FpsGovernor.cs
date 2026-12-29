using System;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// Holds a limit of FPS in a game that is already open, without touching it: the graphics card is slowed down until the
    /// game shows no more images than asked for, and gets its speed back as soon as the game needs it. Less regular than the
    /// limit of the driver, which a game only reads when it starts. To be called about every second.
    /// </summary>
    internal sealed class FpsGovernor
    {
        public const int LowestMhz = 210;

        private readonly IGpuMeter _card;
        private readonly Func<DateTime> _now;
        private int? _highest;
        private int _over, _under, _atLowest;
        private bool _refused;
        private string _game;
        private DateTime _changed;

        /// <summary>The highest frequency allowed now; 0 when the card is free.</summary>
        public int Mhz { get; private set; }

        /// <summary>The card is at its slowest, or cannot be slowed down, and the game still shows too many images.</summary>
        public bool Powerless => _refused || _atLowest >= 5;

        public FpsGovernor(IGpuMeter card, Func<DateTime> now)
        {
            _card = card;
            _now = now;
        }

        public void Release()
        {
            if (Mhz > 0) _card.LimitMhz(0);
            Mhz = _over = _under = _atLowest = 0;
            _refused = false;
        }

        public void Add(GameReading game, int limit, Func<string, bool> isOpen)
        {
            if (_card == null) return;
            if (game.Name == null)
            {
                // Another window is in front: the game goes on behind it.
                if (_game != null && !isOpen(_game))
                {
                    Release();
                    _game = null;
                }
                return;
            }
            if (game.Name != _game)
            {
                if (game.Fps < 5) return; // not a game
                Release();
                _game = game.Name;
            }
            if ((_now() - _changed).TotalSeconds < 0.9 || _refused) return; // the FPS are an average over one second
            if (game.Fps < 5) // loading
            {
                if (Mhz > 0) Set(Mhz * 2);
                return;
            }
            double ratio = game.Fps / limit;
            bool over = ratio > 1.02 && game.Fps > limit + 0.7, under = Mhz > 0 && ratio < 0.95;
            _over = over ? _over + 1 : 0;
            _under = under ? _under + 1 : 0;
            _atLowest = over && Mhz == LowestMhz ? _atLowest + 1 : 0;
            if (over && Mhz != LowestMhz)
            {
                if (Mhz == 0 && _over < 2) return; // one odd second
                int from = Mhz > 0 ? Mhz : _card.ReadMhz() ?? 0;
                if (from == 0) _refused = true;
                else Set(Math.Max(LowestMhz, Math.Min(from - 15, (int)(from / Math.Min(3, ratio)) / 15 * 15)));
            }
            else if (under && (ratio < 0.8 || _under >= 2)) Set(Math.Max(Mhz + 15, (int)(Mhz * Math.Min(2, 1 / ratio)) / 15 * 15));
        }

        private void Set(int mhz)
        {
            _changed = _now();
            _highest = _highest ?? _card.ReadHighestMhz() ?? 3000;
            if (mhz >= _highest) Release();
            else if (_card.LimitMhz(mhz)) Mhz = mhz;
            else
            {
                Release();
                _refused = true;
            }
        }
    }
}
