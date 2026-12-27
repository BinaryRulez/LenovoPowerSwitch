using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace LenovoPowerSwitch.Tests
{
    public sealed class EcoTestTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        private readonly SimulatedLegion _pc = new SimulatedLegion { Mode = PowerMode.Balanced, Load = 15, Game = "witcher3.exe" };
        private readonly ITestOutputHelper _output;
        private EcoTest _test;
        private string _end;

        public EcoTestTests(ITestOutputHelper output)
        {
            _output = output;
            Directory.CreateDirectory(_folder);
            _test = Create();
        }

        public void Dispose() => Directory.Delete(_folder, true);

        private EcoTest Create() => new EcoTest(_folder, _pc, _pc, _pc, _pc, _pc);

        private void Play(int seconds, bool pluggedIn = true)
        {
            for (int i = 0; i < seconds && _test.Active; i++) _end = _test.Step(_pc, _pc.Second(), pluggedIn) ?? _end;
        }

        private string Run(EcoTestPart part)
        {
            _test.Start(_pc);
            _test.Run(_pc, part);
            int seconds = 0;
            while (_test.Describe().Running != EcoTestPart.None)
            {
                Play(1);
                Assert.True(++seconds < 2400, "never ends: " + _test.Describe().Step);
            }
            string report = _test.Describe().Report;
            _output.WriteLine(seconds + " s\r\n" + report);
            Assert.NotNull(_test.Finished);
            CheckFactory();
            return report;
        }

        private void CheckFactory()
        {
            Assert.Equal(PowerMode.Eco, _pc.Mode);
            Assert.Equal(0, _pc.CardLimit);
            Assert.Equal(0u, _pc.Cap);
            foreach (var range in SimulatedLegion.Ranges) Assert.Equal(range.Factory[PowerMode.Eco], _pc.EcoLimits[range.Limit]);
            Assert.All(_pc.Changes, mode => Assert.True(mode == PowerMode.Eco || mode == PowerMode.Balanced || mode == PowerMode.Custom));
            Assert.Equal(FanTable.For(1), _pc.Table); // the factory one
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SaysThatEcoTakesMorePower(bool withMode)
        {
            _pc.EcoTakesPower = !withMode;
            _pc.EcoTakesPowerWithMode = withMode;
            _pc.Quality = 1.2;
            string report = Run(EcoTestPart.Power);
            Assert.Contains("en restant en ECO : OUI, 55 -> 80 W", report);
            Assert.Contains(withMode ? "avec mode" : "sans mode).", report);
            Assert.Contains("GpuPower (+25 W", report);
            Assert.DoesNotContain("CpuPeak (+", report);
            Assert.Contains("Garder alors le ventilateur d'ECO : OUI", report);
            Assert.Contains("Limiter la carte graphique en ECO : OUI", report);
            Assert.Contains("Limiter le processeur en ECO : OUI", report);
            Assert.DoesNotContain("TEST 2", report);
        }

        [Fact]
        public void SaysThatEcoIgnoresThem()
        {
            _pc.Quality = 1.2;
            _pc.IgnoresCap = _pc.IgnoresCardLimit = true;
            string report = Run(EcoTestPart.Power);
            Assert.Contains("en restant en ECO : NON", report);
            Assert.Contains("Limiter la carte graphique en ECO : NON", report);
            Assert.Contains("Limiter le processeur en ECO : NON", report);
        }

        [Fact]
        public void ADriverThatRefusesTheLimitIsReported()
        {
            _pc.Quality = 1.2;
            _pc.RefusesCardLimit = true;
            Assert.Contains("Limiter la carte graphique en ECO : NON, le pilote la refuse", Run(EcoTestPart.Power));
        }

        [Fact]
        public void DoesNotConcludeWhenTheSceneIsTooLight()
        {
            _pc.FpsCap = 30; // of the game
            _pc.CardLimit = 0;
            _pc.GpuBusy = 0.5;
            Assert.Contains("en restant en ECO : PAS DE RÉPONSE", Run(EcoTestPart.Power));
        }

        [Fact]
        public void DoesNotConcludeOnPowerAtTheFpsLimit()
        {
            _pc.Quality = 0.5;
            _pc.FirmwareLimitsFps = true;
            Assert.Contains("PAS DE RÉPONSE sur les puissances : les FPS sont collés à 60", Run(EcoTestPart.Power));
        }

        [Fact]
        public void FindsTheLimitOfALenovoService()
        {
            _pc.Quality = 0.5;
            _pc.ServiceLimitsFps = true;
            string report = Run(EcoTestPart.FpsLimit);
            Assert.Contains("Limiteur à 60 FPS en ECO : OUI, 60 FPS en ECO", report);
            Assert.Contains("Garder ECO sans ce limiteur : OUI", report);
            Assert.Contains("limiter : on -> off", report);
            Assert.DoesNotContain("time :", report);
            Assert.Equal(1, _pc.Resumed);
        }

        [Fact]
        public void SaysThatTheLimitStays()
        {
            _pc.Quality = 0.5;
            _pc.FirmwareLimitsFps = true;
            Assert.Contains("Garder ECO sans ce limiteur : NON", Run(EcoTestPart.FpsLimit));
            Assert.Equal(1, _pc.Resumed);
            _pc.NoService = true;
            Assert.Contains("Garder ECO sans ce limiteur : PAS DE RÉPONSE", Run(EcoTestPart.FpsLimit));
        }

        [Fact]
        public void DoesNotConcludeOnTheLimitInAHeavyScene()
        {
            _pc.FirmwareLimitsFps = true;
            Assert.Contains("PAS DE RÉPONSE sur le limiteur", Run(EcoTestPart.FpsLimit));
        }

        [Fact]
        public void BothPartsAreInTheText()
        {
            _pc.Quality = 0.5;
            Run(EcoTestPart.FpsLimit);
            _pc.Quality = 1.2;
            string report = Run(EcoTestPart.Power);
            Assert.True(report.IndexOf("TEST 1") < report.IndexOf("TEST 2"));
            _test.Stop(_pc);
            _test = Create();
            Assert.Null(_test.Recover(_pc));
            _test.Start(_pc);
            Assert.Equal(report, _test.Describe().Report);
        }

        private void PlayUntilRaised()
        {
            _pc.Quality = 1.2;
            _pc.EcoTakesPower = true;
            _test.Start(_pc);
            _test.Run(_pc, EcoTestPart.Power);
            while (_pc.EcoLimits[PowerLimit.GpuPower] == 55) Play(1);
            Play(5);
        }

        [Fact]
        public void APowerCutLeavesAPartialText()
        {
            PlayUntilRaised();
            _test = Create();
            Assert.NotNull(_test.Recover(_pc));
            CheckFactory();
            Assert.False(_test.Active);
            _test.Start(_pc);
            Assert.Contains("s'est arrêté pendant l'étape", _test.Describe().Report);
            Assert.Contains("ECO normal", _test.Describe().Report);
            _test = Create();
            Assert.Null(_test.Recover(_pc)); // said once
        }

        [Fact]
        public void TheButtonStopsItAndPutsEverythingBack()
        {
            PlayUntilRaised();
            _test.Interrupt(_pc, "arrêté avec le bouton");
            CheckFactory();
            Assert.True(_test.Active);
            Assert.Contains("TEST INTERROMPU", _test.Describe().Report);
        }

        [Fact]
        public void BatteryStopsIt()
        {
            PlayUntilRaised();
            Play(1, pluggedIn: false);
            CheckFactory();
            Assert.Contains("batterie", _test.Describe().Report);
        }

        [Fact]
        public void FnQStopsItAndKeepsTheNewMode()
        {
            PlayUntilRaised();
            _pc.ChangeMode(PowerMode.Balanced);
            Play(1);
            Assert.False(_test.Active);
            Assert.Contains("Fn+Q", _end);
            Assert.Equal(PowerMode.Balanced, _pc.Mode);
        }

        [Fact]
        public void ItWaitsForTheGameThenStopsWhenItCloses()
        {
            _pc.Game = null;
            _test.Start(_pc);
            _test.Run(_pc, EcoTestPart.Power);
            Play(100);
            Assert.True(_test.Describe().WaitsForGame);
            _pc.Game = "witcher3.exe";
            Play(20);
            Assert.False(_test.Describe().WaitsForGame);
            _pc.Game = null;
            _pc.GameClosed = true;
            Play(1);
            Assert.Contains("s'est fermé", _test.Describe().Report);
        }
    }
}
