using System;
using System.IO;
using System.Linq;
using Xunit;

namespace LenovoPowerSwitch.Tests
{
    public sealed class TargetTests
    {
        [Fact]
        public void Never_sends_a_dangerous_fan_table()
        {
            foreach (bool capped in new[] { false, true })
                for (int level = 1; level <= (capped ? 8 : 10); level++)
                {
                    var levels = FanTable.For(level, capped);
                    Assert.Equal(10, levels.Length);
                    for (int i = 0; i < 10; i++) Assert.InRange(levels[i], Math.Max(Math.Min(i + 1, capped ? 8 : 10), level), capped ? 8 : 10);
                    var bytes = FanTable.Bytes(levels);
                    Assert.Equal(64, bytes.Length);
                    Assert.Equal(new byte[] { 1, 0, 0, 0, 0, 0, levels[0], 0, levels[1], 0 }, bytes.Take(10));
                    Assert.All(bytes.Skip(26), b => Assert.Equal(0, b));
                }
            Assert.Equal(new byte[] { 6, 6, 6, 6, 6, 6, 7, 8, 8, 8 }, FanTable.For(6, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => FanTable.For(11));
            Assert.Throws<ArgumentOutOfRangeException>(() => FanTable.For(9, true));
            Assert.Throws<ArgumentException>(() => FanTable.Bytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 50 }));
            Assert.Throws<ArgumentException>(() => FanTable.Bytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 7, 7, 7 }));
            Assert.Throws<ArgumentException>(() => FanTable.Bytes(new byte[] { 0, 2, 3, 4, 5, 6, 7, 8, 9, 10 }));
        }

        [Fact]
        public void Keeps_the_settings_of_version_1_4()
        {
            string path = Path.GetTempFileName();
            File.WriteAllText(path, "mode=Custom\r\nstate=On\r\nfan.Eco=3\r\ncelsius.Eco=75\r\nfan.Custom=7\r\ncelsius.Custom=80\r\ncopied=Eco\r\npower.GpuPower=70\r\n");
            var file = new TargetFile(path);
            Assert.Equal((7, PowerMode.Eco, 70, false, 0), (file.Target.FanLevel, file.Target.Copied, file.Target.Power[PowerLimit.GpuPower], file.Target.Capped, file.Target.GpuMhz));
            Assert.Equal(TargetState.On, file.State);
            // Its other modes could also have a fan speed, which does not exist any more.
            File.WriteAllText(path, "mode=Eco\r\nstate=On\r\nfan.Eco=3\r\n");
            Assert.Equal(TargetState.Off, new TargetFile(path).State);
            File.Delete(path);
        }

        [Fact]
        public void Comes_back_from_the_file()
        {
            string path = Path.GetTempFileName();
            var file = new TargetFile(path) { Target = new Target { Copied = PowerMode.Performance, FanLevel = 9, Capped = true, GpuMhz = 1500 }, State = TargetState.Trying };
            file.Save();
            file = new TargetFile(path);
            Assert.Equal((8, PowerMode.Performance, true, 1500), (file.Target.FanLevel, file.Target.Copied, file.Target.Capped, file.Target.GpuMhz));
            Assert.Equal(TargetState.Trying, file.State);
            File.Delete(path);
        }

        [Fact]
        public void The_limits_come_from_the_curves_of_the_pc()
        {
            var curves = new SimulatedLegion().ReadFanCurves();
            Assert.Equal((91, 73), (HeatLimits.For(curves, 8).Cpu, HeatLimits.For(curves, 8).Gpu));
            Assert.Equal((84, 62), (HeatLimits.For(curves, 6).Cpu, HeatLimits.For(curves, 6).Gpu));
            Assert.Equal((95, 84), (HeatLimits.For(curves, 10).Cpu, HeatLimits.For(curves, 10).Gpu));
            Assert.Equal((95, 84), (HeatLimits.For(new FanCurve[0], 4).Cpu, HeatLimits.For(new FanCurve[0], 4).Gpu));
        }
    }

    /// <summary>On the real power plan of the PC.</summary>
    public class ProcessorTests
    {
        [Fact]
        public void Puts_back_the_processor_limit_left_by_an_older_version()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            string file = Path.GetTempFileName();
            uint before = CpuCap.Current;
            File.WriteAllText(file, CpuCap.Active + ";2500;0");
            new CpuCap(file).Restore();
            Assert.Equal(2500u, CpuCap.Current);
            Assert.False(File.Exists(file));
            File.WriteAllText(file, CpuCap.Active + ";" + before + ";0");
            new CpuCap(file).Restore();
            Assert.Equal(before, CpuCap.Current);
            new CpuCap(file).Restore();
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
