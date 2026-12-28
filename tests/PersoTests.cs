using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace LenovoPowerSwitch.Tests
{
    public abstract class PersoBase : IDisposable
    {
        private protected const string Witcher = "witcher3.exe";
        private protected readonly string Folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        private protected readonly SimulatedLegion Pc = new SimulatedLegion();
        private protected readonly ITestOutputHelper Output;
        private protected TargetControl Control;
        private protected PowerMode? InUse;
        private protected History Results;
        private protected string End;

        protected PersoBase(ITestOutputHelper output)
        {
            Output = output;
            Directory.CreateDirectory(Folder);
            Control = NewControl();
        }

        public void Dispose() => Directory.Delete(Folder, true);

        private protected string Games => Path.Combine(Folder, "Jeux");
        private protected string FilePath => Path.Combine(Folder, "target.txt");
        private protected TargetState Saved => new TargetFile(FilePath).State;
        private protected TargetControl NewControl() => new TargetControl(new TargetFile(FilePath), Games, Results = new History(Path.Combine(Folder, "historique.txt")), Pc, Pc, Pc, mode => InUse = mode, () => Pc.Now);
        private protected TargetStatus Now => Control.Describe(new Status());

        private protected static Target Perso(int fan, PowerMode copied = PowerMode.Balanced, bool capped = false, int mhz = 0, params (PowerLimit, int)[] power) =>
            new Target { Copied = copied, FanLevel = fan, Capped = capped, GpuMhz = mhz, Power = power.ToDictionary(p => p.Item1, p => p.Item2) };

        private protected void Run(int seconds, Action each = null, bool pluggedIn = true)
        {
            for (int i = 0; i < seconds && Control.Active; i++)
            {
                End = Control.Step(Pc, Pc.Second(), pluggedIn) ?? End;
                each?.Invoke();
            }
        }

        private protected void AssertFactory(PowerMode mode)
        {
            Assert.Equal(mode, Pc.Mode);
            Assert.Equal(0, Pc.CardLimit);
            Assert.False(Control.Active);
            Assert.Null(InUse);
            Assert.Equal(TargetState.Off, Saved);
        }
    }

    public sealed class PersoTests : PersoBase
    {
        public PersoTests(ITestOutputHelper output) : base(output) { }

        [Theory]
        [InlineData("Eco", 55, 35, 10)]
        [InlineData("Balanced", 80, 55, 0)]
        [InlineData("Performance", 120, 55, 20)]
        public void Copies_a_mode(string name, int gpu, int cpuInGame, int dynamicBoost)
        {
            Control.Start(Pc, Perso(8, (PowerMode)Enum.Parse(typeof(PowerMode), name)));
            Assert.Equal(PowerMode.Custom, Pc.Mode);
            Assert.Equal((gpu, cpuInGame, dynamicBoost), (Pc.Limits[PowerLimit.GpuPower], Pc.Limits[PowerLimit.CpuInGame], Pc.Limits[PowerLimit.GpuDynamicBoost]));
            Assert.Equal(name, InUse.ToString());
        }

        [Fact]
        public void Only_sends_values_that_the_firmware_allows()
        {
            Control.Start(Pc, Perso(5, PowerMode.Eco, false, 100, (PowerLimit.GpuPower, 500), (PowerLimit.GpuTemperature, 20), (PowerLimit.CpuSustained, 85), (PowerLimit.CpuBoost, 60)));
            Assert.Equal((135, 75), (Pc.Limits[PowerLimit.GpuPower], Pc.Limits[PowerLimit.GpuTemperature]));
            Assert.Equal((85, 85), (Pc.Limits[PowerLimit.CpuBoost], Pc.Limits[PowerLimit.CpuPeak])); // never below the sustained power
            Assert.Equal(900, Pc.CardLimit);
        }

        /// <summary>Reported by a user: ECO copied, then set to the values of balanced, was slower than balanced.</summary>
        [Fact]
        public void Same_values_give_the_same_limits_whatever_the_mode_copied()
        {
            foreach (var wanted in PowerModes.All)
            {
                var factory = PowerPlan.Factory(wanted, SimulatedLegion.Ranges);
                var visible = PowerPlan.Adjustable.ToDictionary(limit => limit, limit => factory[limit]);
                foreach (var copied in PowerModes.All)
                    Assert.Equal(factory, PowerPlan.For(new Target { Copied = copied, Power = visible }, SimulatedLegion.Ranges));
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
        [InlineData(5, "Performance", false)]
        [InlineData(6, "Performance", false)]
        [InlineData(7, "Balanced", false)]
        [InlineData(8, "Performance", false)]
        [InlineData(8, "Performance", true)]
        public void Holds_the_fan_speed(int level, string copied, bool noMeter)
        {
            Pc.NoMeter = noMeter;
            Pc.Game = Witcher;
            Control.Start(Pc, Perso(level, (PowerMode)Enum.Parse(typeof(PowerMode), copied)));
            Run(900);
            int tooFast = 0;
            double least = 999, most = 0;
            Run(1800, () =>
            {
                Assert.True(Pc.Rpm >= SimulatedLegion.Ladder[level - 1] - 1);
                if (Pc.Rpm > SimulatedLegion.Ladder[level - 1] + 100) tooFast++;
                least = Math.Min(least, Pc.Fps);
                most = Math.Max(most, Pc.Fps);
            });
            Output.WriteLine($"level {level}: too fast {tooFast} s of 1800, {least:0.0} to {most:0.0} FPS, CPU {Pc.Cpu:0} °C {Pc.CpuWatts:0} W, GPU {Pc.Gpu:0} °C {Pc.GpuWatts:0} W {Pc.CardLimit} MHz");
            Assert.Null(End);
            Assert.InRange(tooFast, 0, 270);
            Assert.True(least > 0.85 * most);
        }

        [Fact]
        public void Slows_down_the_chip_that_heats()
        {
            Pc.Game = Witcher;
            Pc.CpuDemand = 80;
            Control.Start(Pc, Perso(8, PowerMode.Eco, false, 0, (PowerLimit.CpuInGame, 80), (PowerLimit.CpuSustained, 85)));
            Run(900);
            Assert.True(Pc.Limits[PowerLimit.CpuInGame] < 80);
            Assert.True(Now.CpuWattsLess > 0);
            Assert.Equal(55, Pc.Limits[PowerLimit.GpuPower]);
            Assert.Equal(80, Now.Target.Power[PowerLimit.CpuInGame]); // the settings of the user do not move
        }

        [Fact]
        public void Gives_the_speed_back_when_the_fans_allow_it()
        {
            Pc.Game = Witcher;
            Control.Start(Pc, Perso(6, PowerMode.Balanced));
            Run(900);
            Assert.True(Pc.CardLimit > 0);
            Control.Start(Pc, Perso(10, PowerMode.Balanced));
            Assert.Equal(0, Pc.CardLimit);
            Control.Start(Pc, Perso(6, PowerMode.Balanced));
            Run(900);
            Pc.Game = null;
            Pc.GameClosed = true;
            Run(400);
            Assert.Equal(0, Pc.CardLimit);
        }

        [Fact]
        public void Says_when_it_is_impossible()
        {
            Pc.Game = Witcher;
            Pc.Room = 45;
            Control.Start(Pc, Perso(2));
            Run(1500);
            Assert.True(Now.Raised);
            Assert.False(Now.CannotHold);
            Pc.Room = 75;
            bool said = false;
            Run(1500, () => said |= Now.CannotHold);
            Assert.True(said);
            Assert.True(Control.Active);
        }

        [Fact]
        public void An_impossible_fan_does_not_waste_fps()
        {
            Pc.Game = Witcher;
            Pc.Room = 40;
            Control.Start(Pc, Perso(6, PowerMode.Eco, capped: true));
            Run(1500);
            Output.WriteLine($"level {Now.Level}, {Pc.Fps:0.0} FPS, {Pc.GpuMhz:0} MHz, {Pc.Cpu:0} and {Pc.Gpu:0} °C, {Pc.Rpm:0} rpm");
            Assert.InRange(Now.Level, 7, 8);
            double fps = 0;
            Run(1200, () => fps += Pc.Fps / 1200);
            Assert.True(fps > 1.1 * Pc.FpsAt(Target.LowestGpuMhz), fps + " FPS");
            Assert.True(Pc.Rpm <= SimulatedLegion.Ladder[Now.Level - 1] + 100);
            // Back to the speed asked for once the PC is cool.
            Pc.Room = 20;
            Pc.Game = null;
            Run(600);
            Assert.False(Now.Raised);
        }

        [Fact]
        public void The_cap_comes_back_even_when_the_game_is_too_hot_for_the_speed_asked_for()
        {
            Pc.Game = Witcher;
            Pc.Room = 40;
            Control.Start(Pc, Perso(6, PowerMode.Eco, capped: true));
            Run(1500);
            Pc.Cpu = 130; // a peak
            bool lifted = false;
            Run(40, () => lifted |= Now.Cap == CapState.Lifted);
            Assert.True(lifted);
            Run(900);
            Assert.True(Pc.Gpu > 59);
            Assert.Equal(CapState.Locked, Now.Cap);
        }

        [Fact]
        public void Tells_and_repairs_a_limit_changed_by_another_program()
        {
            Control.Start(Pc, Perso(8, PowerMode.Balanced, false, 0, (PowerLimit.GpuPower, 70)));
            Run(5, () => Assert.DoesNotContain(Now.Power, p => p.Refused));
            Pc.Limits[PowerLimit.GpuPower] = 120;
            Run(40);
            Assert.Equal(70, Pc.Limits[PowerLimit.GpuPower]);
            Pc.IgnoresPower = true;
            Pc.Limits[PowerLimit.GpuPower] = 120;
            Run(40);
            var refused = Now.Power.Single(p => p.Refused);
            Assert.Equal((PowerLimit.GpuPower, 70, 120), (refused.Limit, refused.Asked, refused.Read.Value));
        }

        [Fact]
        public void Stops_and_frees_the_fan_without_a_temperature()
        {
            Control.Start(Pc, Perso(8, capped: true));
            Run(100);
            Pc.MuteTemperature = true;
            Run(6);
            Assert.Contains("température", End);
            AssertFactory(PowerMode.Balanced);
            Assert.Equal(FanTable.For(1), Pc.Table);
        }

        [Fact]
        public void Stops_when_the_fan_does_not_follow()
        {
            Control.Start(Pc, Perso(8));
            Pc.FanStuck = true;
            Run(200);
            Assert.Contains("ventilateur", End);
            AssertFactory(PowerMode.Balanced);
        }

        [Fact]
        public void Leaves_the_mode_chosen_with_the_keyboard()
        {
            Control.Start(Pc, Perso(5, PowerMode.Balanced, false, 1500));
            Run(100);
            Pc.Mode = PowerMode.Eco;
            Run(1);
            Assert.Contains("Fn+Q", End);
            AssertFactory(PowerMode.Eco);
        }

        [Fact]
        public void Puts_everything_back_when_the_start_fails()
        {
            Pc.RefusesTable = true;
            Assert.Throws<InvalidOperationException>(() => Control.Start(Pc, Perso(5)));
            Assert.Equal(PowerMode.Balanced, Pc.Mode);
            Assert.Equal(TargetState.Off, Saved);
        }

        [Fact]
        public void Waits_for_mains_power()
        {
            Control.Start(Pc, Perso(5, PowerMode.Performance, false, 1500));
            Run(100);
            Run(1, pluggedIn: false);
            Assert.Equal(PowerMode.Balanced, Pc.Mode);
            Assert.Equal(0, Pc.CardLimit);
            Assert.True(Now.Paused);
            Run(1);
            Assert.Equal(PowerMode.Custom, Pc.Mode);
            Assert.Equal(1500, Pc.CardLimit);
        }

        [Fact]
        public void Starts_again_after_a_normal_stop_only()
        {
            Control.Start(Pc, Perso(4, PowerMode.Eco, false, 0, (PowerLimit.GpuPower, 70)));
            Assert.Equal(TargetState.Trying, Saved);

            // The PC switches off in the first minute: not again by itself.
            Control = NewControl();
            Assert.NotNull(Control.Recover(Pc, true));
            InUse = null;
            AssertFactory(PowerMode.Eco);

            Control.Start(Pc, Perso(4, PowerMode.Eco, false, 0, (PowerLimit.GpuPower, 70)));
            Run(70);
            Assert.Equal(TargetState.On, Saved);
            Control.Suspend(Pc, true);
            Assert.Equal(PowerMode.Eco, Pc.Mode);
            Assert.Equal(FanTable.For(1), Pc.Table);
            Control = NewControl();
            Assert.Null(Control.Recover(Pc, true));
            Assert.Equal(PowerMode.Custom, Pc.Mode);
            Assert.Equal(4, Now.Target.FanLevel);
            Assert.Equal(70, Pc.Limits[PowerLimit.GpuPower]);
        }

        [Fact]
        public void Sends_everything_again_after_sleep()
        {
            Control.Start(Pc, Perso(5, PowerMode.Balanced, false, 1500, (PowerLimit.GpuPower, 65)));
            Run(10);
            Pc.Limits[PowerLimit.GpuPower] = 80;
            Pc.Table = FanTable.For(1);
            Pc.CardLimit = 0;
            Pc.Now = Pc.Now.AddHours(1);
            Run(1);
            Assert.Equal(65, Pc.Limits[PowerLimit.GpuPower]);
            Assert.Equal(FanTable.For(5), Pc.Table);
            Assert.Equal(1500, Pc.CardLimit);
        }

        [Fact]
        public void Does_not_take_the_custom_mode_of_another_program_for_its_own()
        {
            var status = new Status { Mode = PowerMode.Custom };
            Assert.Equal(PowerMode.Unknown, status.ShownMode);
            Assert.NotEqual(PowerMode.Custom.Name(), status.ModeName);
        }

        // ---- Fan cap

        [Theory]
        [InlineData("Accepts", 1)]
        [InlineData("OnlyBeforeCustomMode", 3)]
        public void The_cap_is_locked_in_the_pc(string low, int modeChanges)
        {
            Pc.Low = (SimulatedLegion.LowTable)Enum.Parse(typeof(SimulatedLegion.LowTable), low);
            Pc.Game = Witcher;
            Control.Start(Pc, Perso(6, PowerMode.Performance, capped: true));
            Assert.Equal(modeChanges, Pc.Changes.Count);
            Assert.Equal(CapState.Locked, Now.Cap);
            Assert.Equal(new byte[] { 6, 6, 6, 6, 6, 6, 7, 8, 8, 8 }, Pc.Table);
            Assert.Equal(120, Pc.Limits[PowerLimit.GpuPower]);
            Run(1500, () => Assert.True(Pc.Rpm <= 3700));
            Control.Stop(Pc, true);
            Assert.Equal(FanTable.For(1), Pc.Table);
        }

        [Theory]
        [InlineData("Replaces")]
        [InlineData("AcceptsButIgnores")]
        public void A_refused_cap_is_said_and_replaced_by_less_power(string low)
        {
            Pc.Low = (SimulatedLegion.LowTable)Enum.Parse(typeof(SimulatedLegion.LowTable), low);
            Pc.Game = Witcher;
            Control.Start(Pc, Perso(8, PowerMode.Performance, capped: true));
            Run(600);
            Assert.Equal(CapState.Refused, Now.Cap);
            Assert.Equal(FanTable.For(8), Pc.Table);
            int changes = Pc.Changes.Count, loud = 0;
            Run(1800, () => loud += Pc.Rpm > 3800 ? 1 : 0);
            Assert.InRange(loud, 0, 180);
            Assert.Equal(changes, Pc.Changes.Count); // it does not insist
        }

        [Fact]
        public void The_factory_curve_comes_back_when_the_pc_is_too_hot()
        {
            Pc.Game = Witcher;
            Control.Start(Pc, Perso(8, PowerMode.Balanced, capped: true));
            Run(300);
            Pc.Room = 60;
            Run(400);
            Assert.Equal(CapState.Lifted, Now.Cap);
            Assert.Equal(FanTable.For(8), Pc.Table);
            Pc.Room = 25;
            Run(600);
            Assert.Equal(CapState.Locked, Now.Cap);
            Assert.Equal(FanTable.For(8, true), Pc.Table);
        }

        [Fact]
        public void The_cap_can_be_removed_and_set_again()
        {
            Control.Start(Pc, Perso(6, capped: true));
            Control.Start(Pc, Perso(6));
            Assert.Equal(CapState.Off, Now.Cap);
            Assert.Equal(FanTable.For(6), Pc.Table);
            Control.Start(Pc, Perso(10, capped: true));
            Assert.Equal(FanTable.For(8, true), Pc.Table);
        }

        [Fact]
        public void The_guard_puts_the_factory_fans_back()
        {
            Control.Start(Pc, Perso(8, PowerMode.Performance, capped: true));
            TargetControl.PutBack(Pc, InUse.Value, true);
            Assert.Equal(PowerMode.Performance, Pc.Mode);
            Assert.Equal(FanTable.For(1), Pc.Table);
            int writes = Pc.Tables.Count;
            TargetControl.PutBack(Pc, PowerMode.Eco, true); // another mode was chosen meanwhile
            Assert.Equal(PowerMode.Performance, Pc.Mode);
            Assert.Equal(writes, Pc.Tables.Count);
        }
    }
}
