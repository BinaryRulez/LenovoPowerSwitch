using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace LenovoPowerSwitch.Tests
{
    public sealed class LimiterTests : IDisposable
    {
        private sealed class Driver : IFrameLimit
        {
            public int Fps;
            public bool Missing;
            public readonly List<int> Written = new List<int>();
            public int Read() => Missing ? throw new InvalidOperationException("missing") : Fps;
            public void Write(int fps)
            {
                Read();
                Written.Add(Fps = fps);
            }
        }

        /// <summary>A card and a game: the FPS follow the frequency, up to what the processor allows.</summary>
        private sealed class Card : IGpuMeter
        {
            public int Limit;
            public bool Refuses;
            public double At2000 = 150, Processor = 1000;
            public double Mhz => Math.Min(Limit > 0 ? Limit : 2400, 2400);
            public double Fps => Math.Min(Processor, At2000 * Math.Pow(Mhz / 2000, 0.85));
            public int? ReadWatts() => null;
            public int? ReadMhz() => (int)Mhz;
            public int? ReadHighestMhz() => 3105;
            public bool LimitMhz(int mhz)
            {
                if (Refuses && mhz > 0) return false;
                Assert.True(mhz == 0 || mhz >= FpsGovernor.LowestMhz);
                Limit = mhz;
                return true;
            }
            public void Rest() { }
        }

        private readonly Card _card = new Card();
        private readonly Random _random = new Random(1);
        private readonly string _path = Path.GetTempFileName();
        private readonly Driver _driver = new Driver();
        private bool _open = true;
        private DateTime _now = new DateTime(2026, 12, 29);

        public void Dispose() => File.Delete(_path);

        private FpsLimiter New() => new FpsLimiter(_driver, _card, _path, game => _open, () => _now);

        private void Play(FpsLimiter limiter, double fps, int seconds, string game = "witcher3.exe")
        {
            for (int i = 0; i < seconds; i++)
            {
                _now = _now.AddSeconds(1);
                limiter.Add(new GameReading { Name = game, Fps = fps });
            }
        }

        [Fact]
        public void Switch_and_number_are_kept()
        {
            var limiter = New();
            Assert.False(limiter.Status.On);
            limiter.Set(false, 72);
            Assert.Empty(_driver.Written); // only the number is remembered
            Assert.Equal(72, New().Status.Fps);
            limiter.Set(true, 72);
            Assert.Equal(72, _driver.Fps);
            Assert.True(New().Status.On);
            limiter.Set(false, 72);
            Assert.Equal(0, _driver.Fps);
            Assert.False(New().Status.On);
            Assert.Equal(72, New().Status.Fps);
        }

        [Theory, InlineData(1, 20), InlineData(9999, 500)]
        public void Only_sensible_numbers(int asked, int applied)
        {
            New().Set(true, asked);
            Assert.Equal(applied, _driver.Fps);
        }

        [Fact]
        public void Follows_the_NVIDIA_settings_and_does_not_remove_what_it_has_not_set()
        {
            _driver.Fps = 90;
            var limiter = New();
            Assert.True(limiter.Status.On);
            Assert.Equal(90, limiter.Status.Fps);
            limiter.Remove();
            Assert.Equal(90, _driver.Fps);
            limiter.Set(true, 60);
            _driver.Fps = 0;
            Assert.False(New().Status.On);
            limiter.Set(true, 60);
            New().Remove();
            Assert.Equal(0, _driver.Fps);
        }

        [Fact]
        public void Lifted_while_learning_even_after_a_crash()
        {
            var limiter = New();
            limiter.Set(true, 60);
            limiter.Lift(true);
            Assert.Equal(0, _driver.Fps);
            Assert.True(limiter.Status.On);
            limiter.Lift(false);
            Assert.Equal(60, _driver.Fps);
            limiter.Lift(true);
            Assert.True(New().Status.On); // killed meanwhile
            Assert.Equal(60, _driver.Fps);
        }

        [Fact]
        public void Off_stays_off_while_learning()
        {
            var limiter = New();
            limiter.Lift(true);
            limiter.Lift(false);
            Assert.Empty(_driver.Written);
        }

        /// <summary>A game started before the limit.</summary>
        private double[] Run(FpsLimiter limiter, int seconds)
        {
            var fps = new double[seconds];
            for (int i = 0; i < seconds; i++)
            {
                fps[i] = _card.Fps;
                Play(limiter, _card.Fps * (0.99 + 0.02 * _random.NextDouble()), 1, "timberborn.exe");
            }
            return fps;
        }

        [Theory, InlineData(60, 150, 1000), InlineData(60, 400, 1000), InlineData(60, 150, 90), InlineData(30, 100, 70), InlineData(120, 300, 200)]
        public void Holds_a_game_that_is_already_open(int limit, double at2000, double processor)
        {
            _card.At2000 = at2000;
            _card.Processor = processor;
            var limiter = New();
            Run(limiter, 5);
            limiter.Set(true, limit);
            Run(limiter, 12);
            foreach (double fps in Run(limiter, 60)) Assert.InRange(fps, limit * 0.93, limit * 1.05);
            Assert.Equal(LimitState.Governed, limiter.Status.State);
            limiter.Set(false, limit);
            Assert.Equal(0, _card.Limit);
        }

        [Fact]
        public void Gives_the_speed_back_when_the_game_needs_it()
        {
            var limiter = New();
            limiter.Set(true, 60);
            Run(limiter, 20);
            Assert.True(_card.Limit > 0);
            _card.At2000 = 40; // a heavy scene
            Run(limiter, 12);
            Assert.Equal(0, _card.Limit);
            _card.At2000 = 150;
            Run(limiter, 12);
            Assert.InRange(_card.Fps, 55, 63);
            limiter.Set(true, 90); // both ways, without starting the game again
            Run(limiter, 12);
            Assert.InRange(_card.Fps, 84, 95);
            limiter.Add(default); // another window in front
            Assert.True(_card.Limit > 0);
            _open = false;
            limiter.Add(default);
            Assert.Equal(0, _card.Limit);
        }

        [Fact]
        public void Free_while_learning_and_at_the_end()
        {
            var limiter = New();
            limiter.Set(true, 60);
            Run(limiter, 20);
            limiter.Lift(true);
            Run(limiter, 20);
            Assert.Equal(0, _card.Limit);
            limiter.Lift(false);
            Run(limiter, 20);
            Assert.True(_card.Limit > 0);
            limiter.Close();
            Assert.Equal(0, _card.Limit);
        }

        [Theory, InlineData(true), InlineData(false)]
        public void Says_when_the_card_is_not_enough(bool refuses)
        {
            _card.Refuses = refuses;
            _card.At2000 = 2000;
            var limiter = New();
            limiter.Set(true, 60);
            Run(limiter, 20);
            Assert.Equal(LimitState.Ignored, limiter.Status.State);
            Assert.Equal(refuses ? 0 : FpsGovernor.LowestMhz, _card.Limit);
        }

        [Fact]
        public void Leaves_the_card_alone_when_the_driver_holds_the_game()
        {
            var limiter = New();
            limiter.Set(true, 60);
            Play(limiter, 60.3, 12);
            Assert.Equal(LimitState.Held, limiter.Status.State);
            Assert.Equal(0, _card.Limit);
            limiter.Set(true, 90); // the game keeps the limit it was started with
            Play(limiter, 60.3, 25);
            Assert.Equal(LimitState.StillThere, limiter.Status.State);
            Assert.Equal(60, limiter.Status.Old);
            limiter.Set(false, 90);
            Play(limiter, 60.3, 25);
            Assert.Equal(LimitState.StillThere, limiter.Status.State);
            Play(limiter, 140, 1);
            Assert.Equal(LimitState.Unknown, limiter.Status.State);
        }

        [Fact]
        public void The_lowest_wish_wins_on_a_shared_card()
        {
            var shared = new SharedCard(_card);
            shared.ForTarget.LimitMhz(1500);
            shared.ForFps.LimitMhz(900);
            Assert.Equal(900, _card.Limit);
            shared.ForTarget.LimitMhz(0);
            Assert.Equal(900, _card.Limit);
            shared.ForTarget.LimitMhz(600);
            Assert.Equal(600, _card.Limit);
            shared.ForFps.LimitMhz(0);
            Assert.Equal(600, _card.Limit);
            shared.ForTarget.LimitMhz(0);
            Assert.Equal(0, _card.Limit);
        }

        [Fact]
        public void Says_when_a_game_keeps_the_limit_while_learning()
        {
            var limiter = New();
            limiter.Set(true, 60);
            limiter.Lift(true);
            Play(limiter, 60, 25);
            Assert.Equal(LimitState.StillThere, limiter.Status.State);
            Play(limiter, 85, 2);
            Assert.Equal(LimitState.Unknown, limiter.Status.State);
        }

        [Fact]
        public void Without_the_driver_nothing_is_offered_until_it_comes()
        {
            _driver.Missing = true;
            var limiter = New();
            Assert.False(limiter.Status.Available);
            Assert.Throws<InvalidOperationException>(() => limiter.Set(true, 60));
            Assert.False(limiter.Status.On);
            _driver.Missing = false;
            limiter.Open();
            Assert.True(limiter.Status.Available);
        }
    }
}
