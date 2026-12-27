using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace LenovoPowerSwitch.Tests
{
    public sealed class TargetTests : IDisposable
    {
        private readonly string _path = Path.GetTempFileName();
        private readonly SimulatedLegion _pc = new SimulatedLegion();
        private readonly ITestOutputHelper _output;
        private TargetControl _control;

        public TargetTests(ITestOutputHelper output)
        {
            _output = output;
            _control = NewControl();
        }

        public void Dispose() => File.Delete(_path);

        private TargetControl NewControl() => new TargetControl(new TargetFile(_path), _pc, _pc, _pc, 3600, () => _pc.Now);

        private string Run(int seconds, Action<Status> each = null)
        {
            for (int i = 0; i < seconds; i++)
            {
                var status = _pc.Second();
                string end = _control.Step(_pc, status, true);
                if (end != null) return end;
                each?.Invoke(status);
            }
            return null;
        }

        private TargetState Saved => new TargetFile(_path).State;

        [Fact]
        public void Never_sends_a_dangerous_fan_table()
        {
            for (int level = 1; level <= 10; level++)
            {
                var levels = FanTable.For(level);
                Assert.Equal(10, levels.Length);
                for (int i = 0; i < 10; i++) Assert.InRange(levels[i], Math.Max(i + 1, level), 10);
                var bytes = FanTable.Bytes(levels);
                Assert.Equal(64, bytes.Length);
                Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, levels[0], 0, levels[1], 0 }, bytes.Take(10));
                Assert.All(bytes.Skip(26), b => Assert.Equal(0, b));
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => FanTable.For(11));
            Assert.Throws<ArgumentException>(() => FanTable.Bytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 50 }));
            Assert.Throws<ArgumentException>(() => FanTable.Bytes(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }));
        }

        [Theory]
        [InlineData(10, 85)]
        [InlineData(10, 70)]
        [InlineData(9, 80)]
        public void Holds_the_temperature_with_the_highest_frequency(int level, int celsius)
        {
            _control.Start(_pc, new Target { FanLevel = level, Celsius = celsius });
            Assert.Null(Run(400));
            double hottest = 0, sum = 0;
            Assert.Null(Run(300, s => { hottest = Math.Max(hottest, _pc.Cpu); sum += _pc.Cpu; }));
            _output.WriteLine($"{hottest:0.0} max, {sum / 300:0.0} mean, {_pc.Mhz} MHz");
            Assert.InRange(hottest, celsius - 4, celsius + 1);
            Assert.InRange(sum / 300, celsius - 4, celsius);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(5)]
        [InlineData(7)]
        public void Holds_the_fan_speed(int level)
        {
            _control.Start(_pc, new Target { FanLevel = level, Celsius = 95 });
            Assert.Null(Run(600));
            int tooFast = 0;
            uint lowest = uint.MaxValue;
            Constraint why = Constraint.None;
            Assert.Null(Run(1800, s =>
            {
                Assert.True(s.Fan >= SimulatedLegion.Ladder[level - 1]);
                if (s.Fan > SimulatedLegion.Ladder[level - 1] + 100) tooFast++;
                lowest = Math.Min(lowest, _pc.Cap);
                why = _control.Describe(s).Constraint;
            }));
            _output.WriteLine($"too fast {tooFast} s of 1800, {lowest} MHz at least, {_pc.Cpu:0} °C");
            Assert.InRange(tooFast, 0, 180);
            Assert.Equal(Constraint.Fan, why);
            Assert.True(lowest > 1400);
        }

        [Fact]
        public void Gives_the_full_speed_back_when_nothing_is_hot()
        {
            _control.Start(_pc, new Target { FanLevel = 10, Celsius = 70 });
            Run(300);
            Assert.NotEqual(0u, _pc.Cap);
            _pc.Load = 15;
            Run(200);
            Assert.Equal(0u, _pc.Cap);
        }

        [Fact]
        public void Says_when_the_graphics_card_makes_it_impossible()
        {
            _pc.GpuDemand = 150;
            _pc.IgnoresPower = true;
            _control.Start(_pc, new Target { FanLevel = 2, Celsius = 60 });
            bool said = false;
            Assert.Null(Run(600, s => said |= _control.Describe(s).CannotHold));
            Assert.True(said);
            Assert.Equal(1400u, _pc.Cap);
        }

        [Fact]
        public void Stops_and_frees_the_fan_without_a_temperature()
        {
            _control.Start(_pc, new Target { FanLevel = 5, Celsius = 80 });
            Run(100);
            _pc.MuteTemperature = true;
            Assert.Contains("température", Run(6));
            AssertFactory(PowerMode.Performance);
        }

        [Fact]
        public void Stops_when_the_fan_does_not_follow()
        {
            _control.Start(_pc, new Target { FanLevel = 8, Celsius = 80 });
            _pc.FanStuck = true;
            Assert.Contains("ventilateur", Run(200));
            Assert.Equal(2, _pc.TablesWritten);
            AssertFactory(PowerMode.Performance);
        }

        [Fact]
        public void Stops_when_the_limit_is_ignored()
        {
            _pc.IgnoresCap = true;
            _control.Start(_pc, new Target { FanLevel = 5, Celsius = 70 });
            Assert.Contains("fréquence", Run(200));
            AssertFactory(PowerMode.Performance);
        }

        [Fact]
        public void Leaves_the_mode_chosen_with_the_keyboard()
        {
            _control.Start(_pc, new Target { FanLevel = 5, Celsius = 80 });
            Run(100);
            _pc.Mode = PowerMode.Eco;
            Assert.Contains("Fn+Q", Run(1));
            AssertFactory(PowerMode.Eco);
        }

        [Fact]
        public void Puts_everything_back_when_the_start_fails()
        {
            _pc.RefusesTable = true;
            Assert.Throws<InvalidOperationException>(() => _control.Start(_pc, new Target { FanLevel = 5, Celsius = 80 }));
            AssertFactory(PowerMode.Performance);
        }

        [Fact]
        public void Waits_for_mains_power()
        {
            _control.Start(_pc, new Target { FanLevel = 5, Celsius = 80 });
            Run(100);
            Assert.Null(_control.Step(_pc, _pc.Second(), false));
            Assert.Equal(PowerMode.Balanced, _pc.Mode);
            Assert.Equal(0u, _pc.Cap);
            Assert.True(_control.Describe(_pc.Second()).Paused);
            Assert.Null(_control.Step(_pc, _pc.Second(), true));
            Assert.Equal(PowerMode.Custom, _pc.Mode);
        }

        [Fact]
        public void Starts_again_after_a_normal_stop_only()
        {
            _control.Start(_pc, new Target { FanLevel = 4, Celsius = 77 });
            Assert.Equal(TargetState.Trying, Saved);

            // The PC switches off in the first minute: not again by itself.
            _control = NewControl();
            Assert.NotNull(_control.Recover(_pc, true));
            AssertFactory(PowerMode.Performance);

            _control.Start(_pc, new Target { FanLevel = 4, Celsius = 77 });
            Run(70);
            Assert.Equal(TargetState.On, Saved);
            _control.Suspend(_pc, true);
            Assert.Equal(PowerMode.Performance, _pc.Mode);
            Assert.Equal(0u, _pc.Cap);
            _control = NewControl();
            Assert.Null(_control.Recover(_pc, true));
            Assert.Equal(PowerMode.Custom, _pc.Mode);
            Assert.Equal(4, _control.Target.FanLevel);
            Assert.Equal(77, _control.Target.Celsius);
        }

        [Theory]
        [InlineData("Eco")]
        [InlineData("Balanced")]
        [InlineData("Performance")]
        public void Works_in_each_mode(string name)
        {
            var mode = (PowerMode)Enum.Parse(typeof(PowerMode), name);
            _pc.Mode = mode;
            _control.Start(_pc, new Target { Mode = mode, FanLevel = 5, Celsius = 80 });
            Assert.Equal(PowerMode.Custom, _pc.Mode);
            Assert.Equal(SimulatedLegion.Ranges.Single(r => r.Limit == PowerLimit.GpuPower).Factory[mode], _pc.Limits[PowerLimit.GpuPower]);
            var status = _pc.Second();
            status.Target = _control.Describe(status);
            Assert.Equal(mode, status.ShownMode);
            _pc.MuteTemperature = true;
            Assert.NotNull(Run(10));
            AssertFactory(mode);
        }

        [Fact]
        public void Goes_from_one_mode_to_another()
        {
            _control.Start(_pc, new Target { Mode = PowerMode.Eco, FanLevel = 2, Celsius = 70 });
            Run(70);
            _control.Start(_pc, new Target { Mode = PowerMode.Balanced, FanLevel = 6, Celsius = 82 });
            Assert.Equal(70, _pc.Limits[PowerLimit.CpuSustained]);
            Run(70);

            var file = new TargetFile(_path);
            Assert.Equal(PowerMode.Balanced, file.Target.Mode);
            var eco = file.All.Single(t => t.Mode == PowerMode.Eco);
            Assert.Equal(2, eco.FanLevel);
            Assert.Equal(70, eco.Celsius);

            _control.Suspend(_pc, true);
            Assert.Equal(PowerMode.Balanced, _pc.Mode);
            _control = NewControl();
            _control.Recover(_pc, true);
            Assert.Equal(70, _pc.Limits[PowerLimit.CpuSustained]);
        }

        [Fact]
        public void Keeps_the_settings_of_version_1_2_0()
        {
            File.WriteAllText(_path, "fan=7\r\ncelsius=78\r\nstate=On\r\n");
            var file = new TargetFile(_path);
            Assert.Equal(PowerMode.Performance, file.Target.Mode);
            Assert.Equal(7, file.Target.FanLevel);
            Assert.Equal(78, file.Target.Celsius);
            Assert.Equal(TargetState.On, file.State);
        }

        [Fact]
        public void Sends_the_fan_table_again_after_sleep()
        {
            _control.Start(_pc, new Target { FanLevel = 5, Celsius = 80 });
            Run(10);
            _pc.Now = _pc.Now.AddHours(1);
            Run(1);
            Assert.Equal(2, _pc.TablesWritten);
        }

        private void AssertFactory(PowerMode mode)
        {
            Assert.Equal(mode, _pc.Mode);
            Assert.Equal(0u, _pc.Cap);
            Assert.False(_control.Active);
            Assert.Equal(TargetState.Off, Saved);
        }
    }

    /// <summary>On the real power plan of the PC.</summary>
    public class CpuCapTests
    {
        [Fact]
        public void Limits_the_processor_and_puts_the_old_limit_back()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            string file = Path.GetTempFileName();
            File.Delete(file);
            uint before = CpuCap.Current;
            var cap = new CpuCap(file);
            cap.Set(2500);
            Assert.Equal(2500u, CpuCap.Current);
            cap.Set(3100);
            Assert.Equal(3100u, CpuCap.Current);
            new CpuCap(file).Restore(); // as after a crash
            Assert.Equal(before, CpuCap.Current);
            Assert.False(File.Exists(file));
            cap.Restore();
            Assert.Equal(before, CpuCap.Current);
        }

        [Fact]
        public void Reads_the_processor_clock()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            using (var clock = new CpuClock())
            {
                System.Threading.Thread.Sleep(1000);
                clock.Read(out double? mhz, out double? load);
                Assert.InRange(load.Value, 0, 100);
                Assert.True(mhz == null || mhz > 100, "MHz: " + mhz);
            }
        }
    }
}
