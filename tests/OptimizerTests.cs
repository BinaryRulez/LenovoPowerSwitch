using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace LenovoPowerSwitch.Tests
{
    public sealed class OptimizerTests : PersoBase
    {
        public OptimizerTests(ITestOutputHelper output) : base(output) { }

        /// <returns>Seconds taken.</returns>
        private int Learn(int level, bool capped = false, int most = 0)
        {
            Pc.Game = Pc.Game ?? Witcher;
            var wanted = Perso(level, capped: capped);
            wanted.LimitsHeat = most > 0;
            wanted.MaxCelsius = most;
            Control.Start(Pc, wanted);
            Control.Optimise();
            int seconds = 0;
            double progress = 0;
            string step = "";
            while (Now.Learning)
            {
                Run(1);
                Assert.True(++seconds < 2400, "never ends: " + Now.Step);
                var status = Now;
                if (!status.Learning) break;
                Assert.True(status.Step == "Mesure de départ" || status.Progress >= progress - 0.1, status.Step + " " + progress + " → " + status.Progress);
                progress = status.Progress;
                if (status.Step != step) Output.WriteLine(seconds + " s, " + Math.Round(100 * progress) + " %: " + (step = status.Step));
            }
            Output.WriteLine(seconds + " s: " + Control.Finished);
            foreach (string line in Directory.GetFiles(Games).SelectMany(File.ReadAllLines)) Output.WriteLine(line);
            return seconds;
        }

        /// <summary>The most FPS that this simulated PC can give for a fan level, all combinations tried.</summary>
        private double Possible(int level, int most = 0)
        {
            var limits = HeatLimits.For(Pc.ReadFanCurves(), level).AtMost(most);
            double fans = Math.Pow(3700.0 / SimulatedLegion.Ladder[level - 1], 0.35), best = 0;
            for (double cpu = 30; cpu <= 60; cpu++)
                for (double gpu = 20; gpu < 110; gpu += 0.5)
                {
                    if (Pc.Room + (1.15 * cpu + 0.1 * gpu) * fans > limits.Cpu + 0.5 || Pc.Room + (0.72 * gpu + 0.15 * cpu) * fans > limits.Gpu + 0.5) continue;
                    best = Math.Max(best, Math.Min(46 / Pc.Quality * Math.Pow((gpu - 15) / 40, 0.35 * 0.85), 60 * Math.Pow(83 * cpu / 2900, 0.8)));
                }
            return best;
        }

        [Theory]
        [InlineData(5, 1, false)]
        [InlineData(6, 1, false)]
        [InlineData(8, 1, false)]
        [InlineData(8, 1, true)]
        [InlineData(8, 0.6, true)]
        [InlineData(10, 1, false)]
        public void Finds_about_the_most_fps_for_the_fan(int level, double quality, bool capped)
        {
            Pc.Quality = quality;
            int seconds = Learn(level, capped);
            var result = Now.Result;
            Assert.True(Now.Exact);
            Output.WriteLine($"possible {Possible(level):0.0}, found {result.Fps:0.0}");
            Assert.InRange(result.Fps, 0.93 * Possible(level), 1.03 * Possible(level));
            Assert.InRange(seconds, 0, 1500);
            Run(300);
            int loud = 0;
            double fps = 0;
            Run(1800, () =>
            {
                fps += Pc.Fps / 1800;
                if (Pc.Rpm > SimulatedLegion.Ladder[level - 1] + 100) loud++;
            });
            Output.WriteLine($"then {fps:0.0} FPS, too fast {loud} s of 1800, {Pc.Cpu:0} and {Pc.Gpu:0} °C");
            Assert.InRange(loud, 0, 180);
            Assert.True(fps > 0.95 * result.Fps);
        }

        [Fact]
        public void Tells_the_effect_of_each_setting()
        {
            Learn(8);
            var profile = Now.Profile;
            Assert.Equal(Knobs.All, profile.Trials.Keys.OrderBy(k => k).ToArray());
            var clock = profile.Trials[Knob.GpuClock];
            Assert.True(clock[0].Share < 0.8 && clock[0].Gpu < -5);
            var processor = profile.Trials[Knob.CpuInGame];
            Assert.True(processor.Last().Cpu > 10);
            Assert.InRange(processor.Last().Share, 0.97, 1.03); // the graphics card is the limit
        }

        [Fact]
        public void A_faster_fan_uses_what_was_learnt()
        {
            int first = Learn(6);
            double slow = Now.Result.Fps;
            int again = Learn(8);
            Assert.True(Now.Result.Fps >= slow);
            Assert.True(again < 0.75 * first, again + " s after " + first);
            var target = Now.Target;
            target.FanLevel = 7; // not learnt: the settings of the slower one
            Control.Start(Pc, target, false);
            Assert.False(Now.Exact);
            Assert.Equal(slow, Now.Result.Fps, 3);
            target.FanLevel = 5;
            Control.Start(Pc, target, false);
            Assert.Null(Now.Result);
        }

        [Fact]
        public void The_settings_come_back_with_the_game()
        {
            Learn(8);
            Run(70);
            var found = Now.Result;
            int watts = found.Power[PowerLimit.CpuInGame];
            Control.Suspend(Pc, true);
            Assert.Equal(0, Pc.CardLimit);

            Pc.Game = null;
            Control = NewControl();
            Assert.Null(Control.Recover(Pc, true));
            Run(5);
            Assert.Equal(found.Power, Now.Target.Power); // before the game too
            Pc.Game = Witcher;
            Run(3);
            Assert.Equal(found.Fps, Now.Result.Fps, 2);
            Assert.Equal(found.Power, Now.Target.Power);

            Pc.Game = null;
            Pc.GameClosed = true;
            Run(3);
            Assert.Equal(watts, Pc.Limits[PowerLimit.CpuInGame]);
            Assert.NotNull(Now.InUse);
        }

        [Fact]
        public void A_slider_changes_the_settings_of_the_game_in_front_only()
        {
            Learn(8);
            var target = Now.Target;
            target.Power = target.Power.ToDictionary(p => p.Key, p => p.Key == PowerLimit.CpuInGame ? 41 : p.Value);
            Control.Start(Pc, target);
            Run(2);
            Assert.Equal(41, Pc.Limits[PowerLimit.CpuInGame]);
            Assert.Equal(0, Now.Result.Fps);
            Assert.Equal(41, GameProfile.Load(Games, Witcher).Results[new Goal(8, 0)].Power[PowerLimit.CpuInGame]);
            Pc.Game = null;
            Pc.GameClosed = true;
            Run(3);
            Assert.Equal(55, Pc.Limits[PowerLimit.CpuInGame]);
        }

        [Fact]
        public void Waits_while_the_game_is_not_in_front()
        {
            Control.Start(Pc, Perso(8));
            Control.Optimise();
            Run(20);
            Assert.True(Now.WaitsForGame);
            Pc.Game = Witcher;
            Run(30);
            Assert.False(Now.WaitsForGame);
            double progress = Now.Progress;
            Pc.Game = null;
            Run(60);
            Assert.True(Now.WaitsForGame);
            Assert.Equal(progress, Now.Progress);
            Pc.GameClosed = true;
            Run(1);
            Assert.False(Now.Learning);
            Assert.NotNull(Now.Message);
            Assert.True(Control.Active);
        }

        [Fact]
        public void Another_graphics_quality_is_learnt_again()
        {
            Learn(8);
            double before = Now.Result.Fps;
            Pc.Quality = 0.7;
            Learn(8);
            Assert.True(Now.Result.Fps > 1.15 * before);
        }

        [Fact]
        public void An_fps_cap_is_reported()
        {
            Pc.FpsCap = 25;
            Learn(8);
            Assert.Contains("V-Sync", Now.Message);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Works_without_the_limit_of_the_graphics_card(bool refused)
        {
            Pc.RefusesCardLimit = refused;
            Pc.IgnoresCardLimit = !refused;
            Learn(8);
            Assert.True(Now.CardRefuses);
            Assert.DoesNotContain(Knob.GpuClock, Now.Profile.Trials.Keys);
            Run(300);
            int loud = 0;
            Run(1800, () => loud += Pc.Rpm > 3800 ? 1 : 0);
            Assert.InRange(loud, 0, 270);
        }

        [Fact]
        public void An_impossible_fan_is_said()
        {
            Pc.Room = 75;
            Learn(2);
            Assert.Contains("Trop chaud", Now.Message);
        }

        [Theory]
        [InlineData(45, 2, false)]
        [InlineData(45, 6, true)]
        [InlineData(40, 6, true)]
        [InlineData(37, 5, true)]
        public void The_most_fps_for_the_slowest_fan_possible(double room, int level, bool capped)
        {
            Pc.Room = room;
            Learn(level, capped);
            Assert.True(Now.Raised && Now.Exact);
            Assert.Null(Now.Message);
            Assert.Contains("impossible dans ce jeu. Le mieux", Control.Finished);
            var result = Now.Result;
            int held = Now.Level;
            Output.WriteLine($"level {held}, possible {Possible(held):0.0}, found {result.Fps:0.0}");
            Assert.InRange(result.Fps, 0.93 * Possible(held), 1.03 * Possible(held));
            double fps = 0;
            int loud = 0;
            Run(300);
            Run(1800, () =>
            {
                fps += Pc.Fps / 1800;
                if (Pc.Rpm > SimulatedLegion.Ladder[held - 1] + 100) loud++;
            });
            Output.WriteLine($"then {fps:0.0} FPS, too fast {loud} s");
            Assert.True(fps > 0.95 * result.Fps);
            Assert.InRange(loud, 0, 180);
            // Known again the next time.
            var saved = GameProfile.Load(Games, Witcher);
            Assert.Equal(held, saved.Lowest);
            Assert.Equal(result.Fps, saved.For(new Goal(level, 0)).Fps, 2);
        }

        [Theory]
        [InlineData(10, 1, 25, 75)]
        [InlineData(10, 0.6, 25, 80)]
        [InlineData(10, 0.5, 30, 80)]
        [InlineData(8, 0.6, 30, 80)]
        public void Respects_a_temperature_and_tells_its_price(int level, double quality, double room, int most)
        {
            Pc.Quality = quality;
            Pc.Room = room;
            Learn(level);
            double free = Now.Result.Fps;
            Output.WriteLine($"free {free:0.0} FPS, {Now.Result.Cpu:0} and {Now.Result.Gpu:0} °C");
            var target = Now.Target;
            target.MaxCelsius = most;
            Control.Start(Pc, target, false);
            Run(1);
            Assert.False(Now.Prices.At(most).Tried);
            Assert.Equal(free, Now.Prices.Free.Value, 1);
            double expected = Now.Prices.At(most).Fps.Value;
            // The lower the temperature, the fewer FPS.
            var all = Enumerable.Range(60, 36).Select(c => Now.Prices.At(c).Fps ?? 0).ToArray();
            for (int i = 1; i < all.Length; i++) Assert.True(all[i] >= all[i - 1] - 1, string.Join(" ", all.Select(f => f.ToString("0"))));

            // Without a new optimisation, the power is only reduced.
            target.LimitsHeat = true;
            Control.Start(Pc, target, false);
            Run(900);
            int hot = 0;
            Run(900, () => hot += Pc.Cpu > most + 2 || Pc.Gpu > most + 2 ? 1 : 0);
            Assert.InRange(hot, 0, 90);

            int seconds = Learn(level, false, most);
            var result = Now.Result;
            Output.WriteLine($"{most} °C: expected {expected:0.0}, found {result.Fps:0.0}, possible {Possible(level, most):0.0}, {result.Cpu:0} and {result.Gpu:0} °C, {seconds} s");
            Assert.True(Now.Exact && Now.Prices.At(most).Tried && !Now.HeatRaised);
            Assert.InRange(result.Fps, 0.93 * Possible(level, most), 1.03 * Possible(level, most));
            Assert.InRange(Math.Max(result.Cpu, result.Gpu), 50, most + 0.5);
            Assert.InRange(expected, 0.9 * result.Fps, 1.1 * result.Fps);
            hot = 0;
            Run(1200, () => hot += Pc.Cpu > most + 2 || Pc.Gpu > most + 2 ? 1 : 0);
            Assert.InRange(hot, 0, 90);
            Assert.Equal(most, Results.Entries[0].Goal.Most);

            target.LimitsHeat = false;
            Control.Start(Pc, target, false);
            Assert.Equal(free, Now.Result.Fps, 2);
            Control.Reuse(Pc, Results.Entries[0].Date);
            Assert.Equal((true, most), (Now.Target.LimitsHeat, Now.Target.MaxCelsius));
            Assert.Equal(result.Fps, Now.Result.Fps, 2);
        }

        [Fact]
        public void An_impossible_temperature_keeps_the_fan_and_the_most_fps()
        {
            Pc.Room = 40;
            Learn(8, true, 62);
            Assert.True(Now.HeatRaised);
            Assert.False(Now.Raised);
            Output.WriteLine($"{Now.Most} °C, {Now.Result.Cpu:0} and {Now.Result.Gpu:0} °C");
            Assert.Contains("62 °C : impossible dans ce jeu. Le mieux", Control.Finished);
            Assert.InRange(Now.Result.Fps, 0.93 * Possible(8, Now.Most), 1.03 * Possible(8, Now.Most));
            int most = Now.Most;
            double fps = Now.Result.Fps, mean = 0;
            Run(1200, () => mean += Pc.Fps / 1200);
            Assert.True(mean > 0.95 * fps, mean + " FPS");
            var saved = GameProfile.Load(Games, Witcher);
            Assert.Equal(most, saved.Results[new Goal(8, 62)].Held);
            Assert.Equal(new Goal(8, 62), Results.Entries[0].Goal);
        }

        [Fact]
        public void An_impossible_temperature_does_not_waste_fps_without_optimising()
        {
            Pc.Game = Witcher;
            Pc.Room = 40;
            var target = Perso(8, PowerMode.Eco);
            target.LimitsHeat = true;
            target.MaxCelsius = 60;
            Control.Start(Pc, target);
            Run(2400);
            Assert.True(Now.HeatRaised && !Now.Raised);
            Output.WriteLine($"{Now.Most} °C, {Pc.Fps:0} FPS");
            Assert.True(Pc.Rpm <= 3800);
        }

        [Fact]
        public void The_temperature_is_saved()
        {
            var target = Perso(8);
            target.LimitsHeat = true;
            target.MaxCelsius = 77;
            Control.Start(Pc, target);
            var saved = new TargetFile(FilePath).Target;
            Assert.Equal((true, 77), (saved.LimitsHeat, saved.MaxCelsius));
            Assert.Equal((false, 80), (new Target().Checked().LimitsHeat, new Target().Checked().MaxCelsius));
        }

        [Fact]
        public void A_result_of_the_history_can_be_named_and_used_again()
        {
            Learn(8, true);
            Learn(6);
            Assert.Equal(new[] { 6, 8 }, Results.Entries.Select(e => e.Goal.Level));
            var first = Results.Entries[1];
            Assert.False(first.Same(Witcher, Now.Result));
            Results.Rename(first.Date, " Novigrad ; é=1 ");
            Control.Stop(Pc, true);
            Control = NewControl();
            Assert.Null(Control.Recover(Pc, true));
            first = Results.Entries[1];
            Assert.Equal(("Novigrad ; é=1", Witcher, 8), (first.Name, first.Game, first.Goal.Level));

            Control.Reuse(Pc, first.Date);
            Run(5);
            Assert.True(first.Same(Witcher, Now.Result));
            Assert.Equal(8, Now.Target.FanLevel);
            Assert.Equal(first.Result.GpuMhz, Pc.CardLimit);
            Control.Reuse(Pc, Results.Entries[0].Date); // the other one, without stopping
            Run(5);
            Assert.True(Results.Entries[0].Same(Witcher, Now.Result));
            Assert.Equal(6, Now.Level);
            Assert.Equal(2, Results.Entries.Length);
        }

        [Fact]
        public void A_result_put_back_in_use_stays_until_the_user_changes_something()
        {
            Learn(8, true);
            var entry = Results.Entries[0];
            Assert.Equal(entry.Date, Now.InUse.Date);
            void AssertUsed()
            {
                Assert.Equal(entry.Date, Now.InUse?.Date);
                Assert.Equal(entry.Result.Power, Now.Target.Power);
                Assert.Equal(entry.Result.GpuMhz, Now.Target.GpuMhz);
            }
            // The game closes, the program too.
            Pc.Game = null;
            Pc.GameClosed = true;
            Run(600);
            AssertUsed();
            Control.Suspend(Pc, true);
            Control = NewControl();
            Control.Recover(Pc, true);
            Run(100);
            AssertUsed();
            // Automatic corrections are not changes.
            Pc.Game = Witcher;
            Pc.GameClosed = false;
            Pc.Room = 40;
            Run(1200);
            AssertUsed();
            Run(10, null, false); // on battery
            Run(100);
            AssertUsed();
            // The same settings asked for again, as a click on "Perso" does.
            Control.Start(Pc, Now.Target, false);
            AssertUsed();

            // Second click: only the mark goes away.
            var limits = Pc.Limits.ToDictionary(p => p.Key, p => p.Value);
            Control.Unmark();
            Run(1);
            Assert.Null(Now.InUse);
            Assert.Equal(entry.Result.Power, Now.Target.Power);
            Pc.Game = null;
            Pc.GameClosed = true;
            Run(300);
            Assert.Equal(entry.Result.Power, Now.Target.Power);

            void Changed(Func<Target, Target> change, bool edited)
            {
                Control.Reuse(Pc, entry.Date);
                AssertUsed();
                Control.Start(Pc, change(Now.Target), edited);
                Assert.Null(Now.InUse);
            }
            Changed(t => { t.FanLevel = 7; return t; }, false);
            Changed(t => { t.Capped = false; return t; }, false);
            Changed(t => { t.LimitsHeat = true; return t; }, false);
            Changed(t => { t.GpuMhz = 1200; return t; }, true);
            Assert.Equal(1200, Pc.CardLimit);
            Control.Reuse(Pc, entry.Date);
            Control.Stop(Pc, true); // another mode
            Control.Start(Pc, Perso(8, capped: true), false);
            Assert.Null(Now.InUse);

            Control.Reuse(Pc, entry.Date);
            Results.Remove(entry.Date);
            Run(1);
            Assert.Null(Now.InUse);
            Assert.Equal(entry.Result.Power, Now.Target.Power);
        }

        [Fact]
        public void Another_optimised_game_uses_its_own_result()
        {
            Learn(8);
            var witcher = Results.Entries[0];
            Control.Stop(Pc, true);
            Pc.Game = "other.exe";
            Pc.Quality = 0.6;
            Learn(8);
            var other = Results.Entries[0];
            Assert.Equal("other.exe", Now.InUse.Game);
            Pc.Game = Witcher;
            Run(5);
            Assert.Equal(witcher.Date, Now.InUse.Date);
            Assert.True(witcher.Same(Witcher, Now.Result));
            Pc.Game = "unknown.exe"; // no result: nothing changes
            Run(5);
            Assert.Equal(witcher.Date, Now.InUse.Date);
            Pc.Game = other.Game;
            Run(5);
            Assert.Equal(other.Date, Now.InUse.Date);
        }

        [Fact]
        public void Favourites_come_first_and_results_can_be_removed()
        {
            string path = Path.Combine(Folder, "historique.txt");
            var result = new HeldResult { Fps = 50, Rpm = 3700, Power = PowerPlan.Factory(PowerMode.Eco, SimulatedLegion.Ranges) };
            var dates = Enumerable.Range(1, 4).Select(day => new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc)).ToArray();
            Results.Add(dates.Select(d => new HistoryEntry { Date = d, Game = Witcher, Goal = new Goal(8, 80), Result = result }).ToArray());
            int[] Days() => new History(path).Entries.Select(e => e.Date.Day).ToArray(); // as read again
            Assert.Equal(new[] { 4, 3, 2, 1 }, Days());
            Results.Rename(dates[1], "nuit");
            Results.Favour(dates[1], true);
            Results.Favour(dates[0], true);
            Assert.Equal(new[] { 2, 1, 4, 3 }, Days());
            Assert.Equal(("nuit", true), (Results.Entries[0].Name, Results.Entries[0].Favourite));
            Results.Rename(dates[1], "jour");
            Assert.True(new History(path).Entries[0].Favourite);
            Results.Favour(dates[1], false);
            Results.Remove(dates[3]);
            Assert.Equal(new[] { 1, 3, 2 }, Days());
            foreach (var date in dates) Results.Remove(date);
            Assert.Empty(Days());
            Assert.False(new History(path).IsNew); // the results of the earlier versions must not come back
        }

        [Fact]
        public void The_history_can_show_only_the_game_being_played()
        {
            var result = new HeldResult { Fps = 50, Rpm = 3700, Power = PowerPlan.Factory(PowerMode.Eco, SimulatedLegion.Ranges) };
            Results.Add(new[] { Witcher, "nwmain.exe", Witcher }.Select((game, i) => new HistoryEntry { Date = new DateTime(2026, 12, 1 + i), Game = game, Goal = new Goal(8, 0), Result = result }).ToArray());
            int Shown(string lastSeen, params string[] open) => History.Only(Results.Entries, Results.Running(lastSeen, open.Contains)).Length;
            Assert.Equal(3, Shown(null));
            Assert.Equal(2, Shown(null, Witcher, "other.exe"));
            Assert.Equal(1, Shown("nwmain.exe", "nwmain.exe", Witcher)); // both open: the one played last
            Assert.Equal(2, Shown("nwmain.exe", Witcher)); // closed since
            Assert.Equal(0, Shown("other.exe", "other.exe", Witcher)); // nothing yet for this one
            var file = new TargetFile(FilePath) { OnlyRunning = true };
            file.Save();
            Assert.True(new TargetFile(FilePath).OnlyRunning);
        }

        [Fact]
        public void The_history_starts_with_the_results_of_the_earlier_versions()
        {
            Learn(8);
            var profile = Now.Profile;
            profile.Results[new Goal(6, 0)] = new HeldResult { Fps = 25, Rpm = 3450, Cpu = 70, Gpu = 64, GpuMhz = 1170, Power = Now.Result.Power }; // 1.5.1 on a real one
            profile.Save(Games);
            Control.Stop(Pc, true);
            File.Delete(Path.Combine(Folder, "historique.txt"));
            Control = NewControl();
            Control.Recover(Pc, true);
            Assert.Equal(new[] { 7, 8 }, Results.Entries.Select(e => e.Goal.Level).OrderBy(l => l));
            Assert.Equal(2, Results.Entries.Select(e => e.Date).Distinct().Count());
            var slow = Results.Entries.Single(e => e.Goal.Level == 7);
            Control.Reuse(Pc, slow.Date);
            Run(5);
            Assert.True(slow.Same(Witcher, Now.Result));
        }

        [Fact]
        public void The_slowest_settings_kept_by_version_1_5_1_are_dropped()
        {
            Learn(8);
            var profile = Now.Profile;
            profile.Results[new Goal(6, 0)] = new HeldResult { Fps = 25, Rpm = 3450, Cpu = 70, Gpu = 64, GpuMhz = 1170, Power = Now.Result.Power };
            profile.Save(Games);
            string path = Path.Combine(Games, Witcher + ".txt");
            File.WriteAllLines(path, File.ReadAllLines(path).Where(l => !l.StartsWith("lowest"))); // as it was then
            Control.Stop(Pc, true);
            Control = NewControl();
            var target = Perso(6, capped: true);
            Control.Start(Pc, target);
            Run(5);
            Assert.Equal(7, Now.Level);
            Assert.Null(Now.Result);
            Run(600);
            Assert.True(Pc.Fps > 30, Pc.Fps + " FPS");
        }

        [Fact]
        public void A_crash_while_learning_does_not_start_again_by_itself()
        {
            Control.Start(Pc, Perso(8, capped: true));
            Run(70);
            Pc.Game = Witcher;
            Control.Optimise();
            Run(100);
            Control = NewControl();
            Assert.NotNull(Control.Recover(Pc, true));
            Assert.Equal(PowerMode.Balanced, Pc.Mode);
            Assert.Equal(FanTable.For(1), Pc.Table);
            Assert.Equal(0, Pc.CardLimit);
        }

        [Fact]
        public void A_hotter_scene_is_slowed_down()
        {
            Learn(8);
            Run(60);
            double before = Pc.GpuWatts;
            Pc.Room = 32;
            Run(900);
            int loud = 0;
            Run(900, () => loud += Pc.Rpm > 3800 ? 1 : 0);
            Assert.True(Pc.GpuWatts < before);
            Assert.InRange(loud, 0, 135);
        }

        [Fact]
        public void A_damaged_profile_is_ignored()
        {
            Directory.CreateDirectory(Games);
            File.WriteAllText(Path.Combine(Games, Witcher + ".txt"), "version=2\r\nfps=6x\r\n");
            Assert.Null(GameProfile.Load(Games, Witcher));
        }
    }
}
