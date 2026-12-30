using System;
using System.IO;
using Xunit;

namespace LenovoPowerSwitch.Tests
{
    public sealed class OldFpsLimitTests : IDisposable
    {
        private readonly string _path = Path.GetTempFileName(), _successor = Path.GetTempFileName();

        public void Dispose()
        {
            File.Delete(_path);
            File.Delete(_successor);
        }

        [Theory]
        [InlineData("on=1 fps=60 own=1 lifted=0", false, "driver")] // 1.10 and 1.11
        [InlineData("on=1 fps=60 own=1 lifted=0", true, "driver")]
        [InlineData("on=1 fps=60 own=1 lifted=0 install=0 rtss=1", false, "rtss")]
        [InlineData("on=1 fps=60 own=1 lifted=0 install=0 rtss=1", true, "")] // QuickFPS has it now
        [InlineData("on=0 fps=60 own=1 lifted=0 install=0 rtss=1", false, "")]
        [InlineData("on=1 fps=60 own=0 lifted=0 install=0 rtss=1", false, "")] // chosen elsewhere by the user
        public void Takes_away_only_what_it_had_set(string text, bool followed, string expected)
        {
            File.WriteAllText(_path, text.Replace(" ", "\r\n"));
            if (!followed) File.Delete(_successor);
            string cleared = "";
            void Clean() => OldFpsLimit.TakeAway(_path, _successor, () => cleared += "driver", () => cleared += "rtss");
            Clean();
            Clean(); // once only
            Assert.Equal(expected, cleared);
            Assert.False(File.Exists(_path));
        }

        [Fact]
        public void Tries_again_at_the_next_start_after_a_failure()
        {
            File.WriteAllText(_path, "on=1\r\nown=1\r\n");
            Assert.Throws<InvalidOperationException>(() => OldFpsLimit.TakeAway(_path, _successor, () => throw new InvalidOperationException(), null));
            Assert.True(File.Exists(_path));
        }
    }
}
