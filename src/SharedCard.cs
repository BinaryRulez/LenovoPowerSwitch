namespace LenovoPowerSwitch
{
    /// <summary>The graphics card has one frequency limit, and two parts of the program need one: the lowest wish wins.</summary>
    internal sealed class SharedCard
    {
        private readonly IGpuMeter _card;
        private readonly Share _first, _second;

        /// <summary>For "Perso".</summary>
        public IGpuMeter ForTarget => _first;
        /// <summary>For the limit of FPS.</summary>
        public IGpuMeter ForFps => _second;

        public SharedCard(IGpuMeter card)
        {
            _card = card;
            _first = new Share(this);
            _second = new Share(this);
        }

        private bool Apply()
        {
            int a = _first.Wish, b = _second.Wish;
            return _card.LimitMhz(a == 0 ? b : b == 0 || a < b ? a : b);
        }

        private sealed class Share : IGpuMeter
        {
            private readonly SharedCard _owner;
            public int Wish;

            public Share(SharedCard owner) => _owner = owner;

            public int? ReadWatts() => _owner._card.ReadWatts();
            public int? ReadMhz() => _owner._card.ReadMhz();
            public int? ReadHighestMhz() => _owner._card.ReadHighestMhz();
            public void Rest() => _owner._card.Rest();

            public bool LimitMhz(int mhz)
            {
                Wish = mhz;
                if (_owner.Apply()) return true;
                if (mhz == 0) return false;
                Wish = 0;
                _owner.Apply();
                return false;
            }
        }
    }
}
