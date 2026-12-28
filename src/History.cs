using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>One result of "Optimiser". Never changed, only replaced: the window reads it from another thread.</summary>
    internal sealed class HistoryEntry
    {
        /// <summary>When it was found, in UTC. It also identifies the entry.</summary>
        public DateTime Date;
        public string Game, Name = "";
        /// <summary>The fan level that was held.</summary>
        public int Level;
        public HeldResult Result;

        public bool Same(string game, HeldResult result) => result != null && game == Game && result.GpuMhz == Result.GpuMhz && Math.Abs(result.Fps - Result.Fps) < 0.01
            && result.Power.Count == Result.Power.Count && result.Power.All(p => Result.Power.TryGetValue(p.Key, out int value) && value == p.Value);

        public HistoryEntry Renamed(string name) => new HistoryEntry { Date = Date, Game = Game, Name = name, Level = Level, Result = Result };
    }

    /// <summary>Every result of "Optimiser", the latest first, kept in a text file.</summary>
    internal sealed class History
    {
        private readonly string _path;

        /// <summary>Replaced at each change.</summary>
        public HistoryEntry[] Entries { get; private set; } = new HistoryEntry[0];

        /// <summary>No file yet: the results of the earlier versions can be added.</summary>
        public bool IsNew { get; }

        public History(string path)
        {
            _path = path;
            IsNew = !File.Exists(path);
            if (!IsNew) Entries = Sorted(File.ReadAllLines(path).Select(Parse).Where(e => e != null));
        }

        private static HistoryEntry[] Sorted(IEnumerable<HistoryEntry> entries) => entries.OrderByDescending(e => e.Date).ToArray();

        public void Add(params HistoryEntry[] entries)
        {
            var all = Entries.ToList();
            foreach (var entry in entries)
            {
                while (all.Any(e => e.Date == entry.Date)) entry.Date = entry.Date.AddTicks(1);
                all.Add(entry);
            }
            Change(Sorted(all));
        }

        public void Rename(DateTime date, string name) => Change(Entries.Select(e => e.Date == date ? e.Renamed(name.Trim()) : e).ToArray());

        private void Change(HistoryEntry[] entries)
        {
            Entries = entries;
            File.WriteAllLines(_path + ".new", entries.Select(Line));
            File.Delete(_path);
            File.Move(_path + ".new", _path);
        }

        private static string Line(HistoryEntry e) => string.Join(";", new[]
        {
            e.Date.Ticks.ToString(CultureInfo.InvariantCulture), Uri.EscapeDataString(e.Game), Uri.EscapeDataString(e.Name), e.Level.ToString(CultureInfo.InvariantCulture),
        }.Concat(e.Result.Fields()));

        /// <returns>Null for a damaged line.</returns>
        private static HistoryEntry Parse(string line)
        {
            var parts = line.Split(';');
            try
            {
                return new HistoryEntry
                {
                    Date = new DateTime(long.Parse(parts[0], CultureInfo.InvariantCulture), DateTimeKind.Utc), Game = Uri.UnescapeDataString(parts[1]), Name = Uri.UnescapeDataString(parts[2]),
                    Level = Math.Max(1, Math.Min(FanTable.Levels, int.Parse(parts[3]))), Result = HeldResult.Parse(parts, 4),
                };
            }
            catch (Exception ex) when (ex is FormatException || ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException) { return null; }
        }
    }
}
