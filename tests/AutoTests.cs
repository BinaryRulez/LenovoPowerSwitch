using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace LenovoPowerSwitch.Tests
{
    public sealed class AutoTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        private readonly SimulatedLegion _pc = new SimulatedLegion { Mode = PowerMode.Balanced, Load = 30 };
        private readonly ITestOutputHelper _output;
        private AutoControl _auto;
        private string _end;

        public AutoTests(ITestOutputHelper output)
        {
            _output = output;
            Directory.CreateDirectory(_folder);
            _auto = Create();
        }

        public void Dispose() => Directory.Delete(_folder, true);

        private AutoControl Create() => new AutoControl(_folder, _pc, _pc, _pc, _pc);

        private void Play(int seconds, bool pluggedIn = true)
        {
            for (int i = 0; i < seconds && _auto.Active; i++) _end = _auto.Step(_pc, _pc.Second(), pluggedIn) ?? _end;
        }

        /// <returns>Seconds taken.</returns>
        private int Learn(int fan)
        {
            _auto.Start(_pc, fan);
            _pc.Game = "witcher3.exe";
            _auto.Learn();
            int seconds = 0;
            double progress = 0;
            while (_auto.Describe().Learning)
            {
                Play(1);
                Assert.True(++seconds < 2400, "never ends: " + _auto.Describe().Step);
                var status = _auto.Describe();
                if (status.Learning) Assert.True(status.Progress >= progress - 0.12, status.Step + " " + progress + " → " + status.Progress);
                progress = status.Progress;
            }
            var end = _auto.Describe();
            _output.WriteLine(seconds + " s, " + _pc.Mode + ", " + _auto.Finished + " " + end.Message);
            foreach (var effect in end.Effects) _output.WriteLine(effect.Knob + " " + effect.Correlation + " " + effect.Fps);
            foreach (var offer in end.Offers) _output.WriteLine(offer.Key + " → " + offer.Value);
            foreach (string line in Directory.GetFiles(Path.Combine(_folder, "Jeux")).SelectMany(File.ReadAllLines)) _output.WriteLine(line);
            return seconds;
        }

        [Fact]
        public void EcoIsRaisedWhenThePcReallyAppliesIt()
        {
            _pc.EcoTakesPower = true;
            Learn(4);
            Assert.Equal(PowerMode.Eco, _pc.Mode);
            Assert.True(_pc.EcoLimits[PowerLimit.GpuPower] > 55);
            Assert.Contains(_auto.Describe().Effects, e => e.Knob == Knob.Power);
            Play(400);
            Assert.InRange(_pc.Rpm, 0, 2460);
            Assert.True(_pc.Fps > 53, _pc.Fps + " FPS");
        }

        [Fact]
        public void BalancedIsHeldBackWhenEcoIgnoresTheValues()
        {
            Learn(5);
            Assert.Equal(PowerMode.Balanced, _pc.Mode);
            Assert.True(_pc.CardLimit > 0 || _pc.Cap > 0);
            Assert.DoesNotContain(_auto.Describe().Effects, e => e.Knob == Knob.Power);
            Play(900);
            int loud = 0;
            for (int i = 0; i < 3600; i++)
            {
                Play(1);
                if (_pc.Rpm > 2820) loud++;
            }
            Assert.True(loud < 360, loud + " s too fast in an hour");
        }

        [Fact]
        public void OnlyTheSettingThatSlowsTheGameIsCorrelated()
        {
            _pc.EcoTakesPower = true;
            Learn(6);
            var effects = _auto.Describe().Effects;
            Assert.True(effects.Single(e => e.Knob == Knob.GpuClock).Correlation > 0.9);
            Assert.True(effects.Single(e => e.Knob == Knob.GpuClock).Fps > 10);
            Assert.InRange(_auto.Describe().Precision.Value, 0, 3);
        }

        [Fact]
        public void AFasterFanNeverGivesLess()
        {
            _pc.EcoTakesPower = true;
            Learn(3);
            double slow = _auto.Describe().Best.Fps;
            int again = Learn(7);
            Assert.True(_auto.Describe().Best.Fps >= slow);
            Assert.True(again < 700, "what was learnt is used again: " + again + " s");
        }

        [Fact]
        public void TheProfileComesBackWithTheGame()
        {
            _pc.EcoTakesPower = true;
            Learn(5);
            Play(70);
            int card = _pc.CardLimit;
            uint processor = _pc.Cap;
            _auto.Suspend(_pc);
            Assert.Equal(0, _pc.CardLimit);
            Assert.Equal(0u, _pc.Cap);
            Assert.Equal(55, _pc.EcoLimits[PowerLimit.GpuPower]);

            _pc.Game = null;
            _auto = Create();
            Assert.Null(_auto.Recover(_pc));
            Assert.True(_auto.Active);
            Play(5);
            Assert.False(_auto.Describe().Known);
            _pc.Game = "witcher3.exe";
            Play(3);
            Assert.True(_auto.Describe().Known);
            Assert.Equal(card, _pc.CardLimit);
            Assert.Equal(processor, _pc.Cap);

            _pc.Game = "another.exe";
            _pc.GameClosed = true; // the first one
            Play(3);
            Assert.False(_auto.Describe().Known);
            Assert.Equal(0, _pc.CardLimit);
        }

        [Fact]
        public void LearningWaitsWhileTheGameIsNotInFront()
        {
            _auto.Start(_pc, 5);
            _auto.Learn();
            Play(20);
            Assert.True(_auto.Describe().WaitsForGame);
            _pc.Game = "witcher3.exe";
            Play(30);
            Assert.False(_auto.Describe().WaitsForGame);
            double progress = _auto.Describe().Progress;
            _pc.Game = null;
            Play(60);
            Assert.True(_auto.Describe().WaitsForGame);
            Assert.Equal(progress, _auto.Describe().Progress);
            _pc.GameClosed = true;
            Play(1);
            Assert.False(_auto.Describe().Learning);
            Assert.NotNull(_auto.Describe().Message);
        }

        [Fact]
        public void AnotherGraphicsQualityIsLearntAgain()
        {
            _pc.EcoTakesPower = true;
            Learn(5);
            double before = _auto.Describe().Best.Fps;
            _pc.Quality = 0.7;
            Learn(5);
            Assert.True(_auto.Describe().Best.Fps > 1.15 * before);
        }

        [Fact]
        public void AnFpsCapIsReported()
        {
            _pc.EcoTakesPower = true;
            _pc.FpsCap = 30;
            Learn(5);
            Assert.Contains("V-Sync", _auto.Describe().Message);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WorksWithoutTheLimitOfTheGraphicsCard(bool refused)
        {
            _pc.RefusesCardLimit = refused;
            _pc.IgnoresCardLimit = !refused;
            _pc.EcoTakesPower = true;
            Learn(5);
            Assert.DoesNotContain(_auto.Describe().Effects, e => e.Knob == Knob.GpuClock);
            Assert.Contains("NVIDIA", _auto.Describe().Message);
            Play(300);
            Assert.InRange(_pc.Rpm, 0, 2820);
        }

        [Fact]
        public void EverythingIsPutBackAtTheEnd()
        {
            _pc.EcoTakesPower = true;
            Learn(4);
            _auto.Stop(_pc);
            Assert.Equal(0, _pc.CardLimit);
            Assert.Equal(0u, _pc.Cap);
            foreach (var range in SimulatedLegion.Ranges) Assert.Equal(range.Factory[PowerMode.Eco], _pc.EcoLimits[range.Limit]);
        }

        [Fact]
        public void OnBatteryItLetsGoThenComesBack()
        {
            Learn(5);
            Play(1, pluggedIn: false);
            Assert.True(_auto.Describe().Paused);
            Assert.Equal(0, _pc.CardLimit);
            Assert.Equal(0u, _pc.Cap);
            Play(3);
            Assert.True(_auto.Active);
            Assert.True(_pc.CardLimit > 0 || _pc.Cap > 0);
        }

        [Fact]
        public void FnQStopsIt()
        {
            _auto.Start(_pc, 5);
            _pc.Mode = PowerMode.Performance;
            Play(1);
            Assert.False(_auto.Active);
            Assert.Contains("Fn+Q", _end);
            Assert.Equal(PowerMode.Performance, _pc.Mode);
        }

        [Fact]
        public void APowerCutWhileRaisingEcoIsNeverTriedAgain()
        {
            _pc.EcoTakesPower = true;
            _pc.Game = "witcher3.exe";
            _auto.Start(_pc, 5);
            _auto.Learn();
            while (_pc.EcoLimits[PowerLimit.GpuPower] == 55) Play(1);

            _auto = Create(); // the PC restarts
            Assert.NotNull(_auto.Recover(_pc));
            Assert.False(_auto.Active);
            Assert.Equal(55, _pc.EcoLimits[PowerLimit.GpuPower]);
            _pc.Written.Clear();
            Learn(5);
            Assert.DoesNotContain(_pc.Written, w => w.Key == PowerLimit.GpuPower && w.Value > 55);
            Assert.Equal(PowerMode.Balanced, _pc.Mode);
        }

        [Fact]
        public void TheLoudCustomModeIsNeverUsed()
        {
            _pc.EcoTakesPower = true;
            Learn(5);
            Assert.All(_pc.Changes, mode => Assert.True(mode == PowerMode.Eco || mode == PowerMode.Balanced));
            Assert.Equal(0, _pc.TablesWritten);
        }

        [Fact]
        public void AWarmerSceneIsSlowedDown()
        {
            _pc.EcoTakesPower = true;
            Learn(4);
            Play(60);
            double before = _pc.GpuWatts;
            _pc.Load = 75;
            Play(900);
            Assert.True(_pc.GpuWatts < before || _pc.Cap > 0);
        }

        [Fact]
        public void ADamagedProfileIsIgnored()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "Jeux"));
            File.WriteAllText(Path.Combine(_folder, "Jeux", "witcher3.exe.txt"), "version=1\r\ntop=6x\r\n");
            Assert.Null(GameProfile.Load(Path.Combine(_folder, "Jeux"), "witcher3.exe"));
        }
    }
}
