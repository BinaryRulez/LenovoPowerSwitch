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
            public bool IsRunning { get; set; } = true;
            public void Run() => IsRunning = true;
            public readonly List<int> Written = new List<int>();
            public int Read() => Missing ? throw new InvalidOperationException("missing") : Fps;
            public void Write(int fps)
            {
                Read();
                Written.Add(Fps = fps);
            }
        }

        private readonly string _path = Path.GetTempFileName();
        private readonly Driver _driver = new Driver();
        private bool _open = true;
        private DateTime _now = new DateTime(2026, 12, 29);

        public void Dispose() => File.Delete(_path);

        private FpsLimiter New() => new FpsLimiter(_driver, _path, game => _open, () => _now);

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
        public void Follows_the_limiter_and_does_not_remove_what_it_has_not_set()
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

        [Fact]
        public void Says_whether_the_game_follows()
        {
            var limiter = New();
            limiter.Set(true, 60);
            Play(limiter, 85, 12);
            Assert.Equal(LimitState.Ignored, limiter.Status.State);
            Play(limiter, 60.2, 4);
            Assert.Equal(LimitState.Held, limiter.Status.State);
            limiter.Set(true, 50);
            Play(limiter, 44, 12); // cannot reach it: nothing to say
            Assert.Equal(LimitState.Unknown, limiter.Status.State);
            Play(limiter, 80, 12);
            limiter.Add(default); // another window in front
            Assert.Equal(LimitState.Ignored, limiter.Status.State);
            _open = false;
            limiter.Add(default);
            Assert.Equal(LimitState.Unknown, limiter.Status.State);
        }

        [Fact]
        public void Starts_the_program_with_the_limit_and_says_when_it_is_closed()
        {
            _driver.IsRunning = false;
            var limiter = New();
            Play(limiter, 60, 60);
            Assert.False(_driver.IsRunning); // no limit, no need
            limiter.Set(true, 60);
            Assert.True(_driver.IsRunning);
            _driver.IsRunning = false; // closed by the user: not started again and again
            Play(limiter, 90, 60);
            Assert.False(_driver.IsRunning);
            Assert.Equal(LimitState.Closed, limiter.Status.State);
            limiter = New(); // the next start of Windows
            Play(limiter, 60, 20);
            Assert.False(_driver.IsRunning);
            Play(limiter, 60, 20);
            Assert.True(_driver.IsRunning);
        }

        [Fact]
        public void Takes_the_limit_of_versions_1_10_and_1_11_out_of_the_driver()
        {
            var written = new List<int>();
            File.WriteAllText(_path, "on=1\r\nfps=72\r\nown=1\r\nlifted=0\r\n");
            _driver.Missing = true; // not installed yet
            for (int i = 0; i < 2; i++) FpsLimiter.LeaveDriver(_path, written.Add);
            Assert.Equal(new[] { 0 }, written);
            Assert.False(New().Status.Available);
            _driver.Missing = false;
            Assert.True(New().Status.On);
            Assert.Equal(72, _driver.Fps);
            File.WriteAllText(_path, "on=1\r\nfps=72\r\nown=0\r\nlifted=0\r\n"); // the user's own
            FpsLimiter.LeaveDriver(_path, written.Add);
            Assert.Single(written);
            _driver.Fps = 0;
            Assert.False(New().Status.On);
        }

        [Fact]
        public void Without_the_limiter_nothing_is_offered_until_it_comes()
        {
            _driver.Missing = true;
            var limiter = New();
            Assert.False(limiter.Status.Available);
            Assert.Throws<InvalidOperationException>(() => limiter.Set(true, 60));
            Assert.False(limiter.Status.On);
            _driver.Missing = false;
            limiter.Look();
            Assert.True(limiter.Status.Available);
        }
    }
}
