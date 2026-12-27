using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace LenovoPowerSwitch.Tests
{
    /// <summary>The "Perso" mode: its own power limits, and a graphics card that follows the fans.</summary>
    public sealed class PersoTests : IDisposable
    {
        private readonly string _path = Path.GetTempFileName();
        private readonly SimulatedLegion _pc = new SimulatedLegion { Mode = PowerMode.Balanced, Load = 35 };
        private readonly ITestOutputHelper _output;
        private TargetControl _control;

        public PersoTests(ITestOutputHelper output)
        {
            _output = output;
            _control = NewControl();
        }

        public void Dispose() => File.Delete(_path);

        private TargetControl NewControl() => new TargetControl(new TargetFile(_path), _pc, _pc, _pc, 3600, () => _pc.Now);

        private static Target Perso(int fan, PowerMode copied = PowerMode.Balanced, params (PowerLimit, int)[] power) => new Target
        {
            Mode = PowerMode.Custom, Copied = copied, FanLevel = fan, Celsius = 90, Power = power.ToDictionary(p => p.Item1, p => p.Item2),
        };

        private void Run(int seconds, Action<TargetStatus> each = null)
        {
            for (int i = 0; i < seconds; i++)
            {
                var status = _pc.Second();
                Assert.Null(_control.Step(_pc, status, true));
                each?.Invoke(_control.Describe(status));
            }
        }

        [Theory]
        [InlineData("Eco", 55, 35, 10)]
        [InlineData("Balanced", 80, 55, 0)]
        [InlineData("Performance", 120, 55, 20)]
        public void Copies_a_mode(string name, int gpu, int cpuInGame, int dynamicBoost)
        {
            _control.Start(_pc, Perso(5, (PowerMode)Enum.Parse(typeof(PowerMode), name)));
            Assert.Equal(PowerMode.Custom, _pc.Mode);
            Assert.Equal(gpu, _pc.Limits[PowerLimit.GpuPower]);
            Assert.Equal(cpuInGame, _pc.Limits[PowerLimit.CpuInGame]);
            Assert.Equal(dynamicBoost, _pc.Limits[PowerLimit.GpuDynamicBoost]);
        }

        [Fact]
        public void Only_sends_values_that_the_firmware_allows()
        {
            _control.Start(_pc, Perso(5, PowerMode.Eco, (PowerLimit.GpuPower, 500), (PowerLimit.GpuTemperature, 20), (PowerLimit.CpuSustained, 85), (PowerLimit.CpuBoost, 60)));
            Assert.Equal(135, _pc.Limits[PowerLimit.GpuPower]);
            Assert.Equal(75, _pc.Limits[PowerLimit.GpuTemperature]);
            Assert.Equal(85, _pc.Limits[PowerLimit.CpuBoost]); // never below the sustained power
            Assert.Equal(85, _pc.Limits[PowerLimit.CpuPeak]);
            Assert.DoesNotContain(_pc.Written, w => w.Key == PowerLimit.WholeChip);
        }

        /// <summary>Reported by a user: ECO copied, then set to the values of balanced, was slower than balanced.</summary>
        [Fact]
        public void Same_values_give_the_same_limits_whatever_the_mode_copied()
        {
            foreach (var wanted in PowerModes.All)
            {
                var factory = PowerPlan.For(new Target { Mode = wanted }, SimulatedLegion.Ranges);
                var visible = PowerPlan.Adjustable.ToDictionary(limit => limit, limit => factory[limit]);
                foreach (var copied in PowerModes.All)
                    Assert.Equal(factory, PowerPlan.For(new Target { Mode = PowerMode.Custom, Copied = copied, Power = visible }, SimulatedLegion.Ranges));
            }
        }

        [Fact]
        public void Goes_to_the_nearest_step()
        {
            var range = new PowerRange { Min = 55, Max = 138, Step = 5 };
            Assert.Equal(new[] { 55, 70, 75, 135, 135 }, new[] { 0, 72, 73, 137, 900 }.Select(range.Snap));
            range.Values = new[] { 60, 80, 115 };
            Assert.Equal(new[] { 60, 80, 115 }, new[] { 55, 90, 138 }.Select(range.Snap));
        }

        [Theory]
        [InlineData(5, false)]
        [InlineData(5, true)]
        [InlineData(6, false)]
        [InlineData(7, false)]
        public void Slows_the_graphics_card_down_to_hold_the_fans(int level, bool noMeter)
        {
            _pc.NoMeter = noMeter;
            _pc.GpuDemand = 200;
            _control.Start(_pc, Perso(level, PowerMode.Performance));
            Run(900);
            int tooFast = 0, least = 999, most = 0, writes = _pc.Written.Count;
            Run(1800, s =>
            {
                if (_pc.Rpm > SimulatedLegion.Ladder[level - 1] + 100) tooFast++;
                least = Math.Min(least, s.GpuLimitWatts.Value);
                most = Math.Max(most, s.GpuLimitWatts.Value);
            });
            writes = _pc.Written.Count - writes;
            _output.WriteLine($"level {level}: too fast {tooFast} s of 1800, {least} to {most} W, {writes} writes, CPU {_pc.Cpu:0} °C {_pc.Mhz} MHz, GPU {_pc.Gpu:0} °C");
            Assert.InRange(tooFast, 0, 270);
            Assert.True(most < 120);
            Assert.InRange(writes, 0, 60);
        }

        [Fact]
        public void Gives_the_power_back_when_the_fans_allow_it()
        {
            _pc.GpuDemand = 200;
            _control.Start(_pc, Perso(5, PowerMode.Balanced));
            Run(900);
            int low = _pc.Limits[PowerLimit.GpuPower];
            Assert.True(low < 80);
            _control.Start(_pc, Perso(10, PowerMode.Balanced));
            Assert.Equal(low, _pc.Limits[PowerLimit.GpuPower]); // goes on from there
            Run(900);
            Assert.Equal(80, _pc.Limits[PowerLimit.GpuPower]);
        }

        [Fact]
        public void Slows_the_processor_down_when_it_is_the_one_that_heats()
        {
            _pc.Load = 100;
            _control.Start(_pc, Perso(5));
            Run(900);
            Assert.Equal(80, _pc.Limits[PowerLimit.GpuPower]);
            Assert.NotEqual(0u, _pc.Cap);
            Assert.True(_pc.Rests > 0 || _pc.Gpu >= 50);
        }

        [Fact]
        public void Forgets_the_last_game()
        {
            _pc.GpuDemand = 200;
            _control.Start(_pc, Perso(4, PowerMode.Performance));
            Run(900);
            _pc.GpuDemand = 5;
            _pc.Load = 5;
            Run(400);
            Assert.Equal(120, _pc.Limits[PowerLimit.GpuPower]);
        }

        [Fact]
        public void Tells_and_repairs_a_limit_changed_by_another_program()
        {
            _control.Start(_pc, Perso(8, PowerMode.Balanced, (PowerLimit.GpuPower, 70)));
            Run(5, s => Assert.DoesNotContain(s.Power, p => p.Refused));
            _pc.Limits[PowerLimit.GpuPower] = 120;
            Run(40);
            Assert.Equal(70, _pc.Limits[PowerLimit.GpuPower]);

            _pc.IgnoresPower = true;
            _pc.Limits[PowerLimit.GpuPower] = 120;
            Run(40);
            var refused = _control.Describe(_pc.Second()).Power.Single(p => p.Refused);
            Assert.Equal((PowerLimit.GpuPower, 70, 120), (refused.Limit, refused.Asked, refused.Read.Value));
        }

        [Fact]
        public void Comes_back_to_the_mode_copied_and_remembers_the_settings()
        {
            _control.Start(_pc, Perso(6, PowerMode.Eco, (PowerLimit.GpuPower, 70), (PowerLimit.CpuInGame, 40)));
            Run(70);
            _control.Suspend(_pc, true);
            Assert.Equal(PowerMode.Eco, _pc.Mode);

            _pc.Limits[PowerLimit.GpuPower] = 80;
            _control = NewControl();
            Assert.Null(_control.Recover(_pc, true));
            Assert.Equal(PowerMode.Custom, _pc.Mode);
            Assert.Equal(PowerMode.Custom, _control.Target.Mode);
            Assert.Equal(PowerMode.Eco, _control.Target.Copied);
            Assert.Equal(70, _pc.Limits[PowerLimit.GpuPower]);
            Assert.Equal(40, _pc.Limits[PowerLimit.CpuInGame]);
            Assert.Equal(55, _pc.Limits[PowerLimit.CpuSustained]);

            _control.Stop(_pc, true);
            Assert.Equal(PowerMode.Eco, _pc.Mode);
        }

        [Fact]
        public void Does_not_take_the_custom_mode_of_another_program_for_its_own()
        {
            var status = new Status { Mode = PowerMode.Custom };
            Assert.Equal(PowerMode.Unknown, status.ShownMode);
            Assert.NotEqual(PowerMode.Custom.Name(), status.ModeName);
        }

        [Fact]
        public void Sends_everything_again_after_sleep()
        {
            _control.Start(_pc, Perso(5, PowerMode.Balanced, (PowerLimit.GpuPower, 65)));
            Run(10);
            _pc.Limits[PowerLimit.GpuPower] = 80;
            _pc.Now = _pc.Now.AddHours(1);
            Run(1);
            Assert.Equal(65, _pc.Limits[PowerLimit.GpuPower]);
        }
    }
}
