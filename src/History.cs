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
        /// <summary>The fan level that was held, and the temperature asked for.</summary>
        public Goal Goal;
        public HeldResult Result;
        /// <summary>Kept at the top.</summary>
        public bool Favourite;

        public bool Same(string game, HeldResult result) => result != null && game == Game && result.GpuMhz == Result.GpuMhz && Math.Abs(result.Fps - Result.Fps) < 0.01
            && result.Power.Count == Result.Power.Count && result.Power.All(p => Result.Power.TryGetValue(p.Key, out int value) && value == p.Value);

        public HistoryEntry With(string name, bool favourite) => new HistoryEntry { Date = Date, Game = Game, Name = name, Goal = Goal, Result = Result, Favourite = favourite };
    }

    /// <summary>Every result of "Optimiser", the favourites first, then the latest, kept in a text file.</summary>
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

        /// <summary>The game being played: the last one seen in front while it is open, otherwise the ones of the history that are open.</summary>
        public string[] Running(string lastSeen, Func<string, bool> isOpen) =>
            lastSeen != null && isOpen(lastSeen) ? new[] { lastSeen } : Entries.Select(e => e.Game).Distinct().Where(isOpen).ToArray();

        /// <param name="running">Only these games; everything is shown when there is none.</param>
        public static HistoryEntry[] Only(HistoryEntry[] entries, string[] running) => running.Length == 0 ? entries : entries.Where(e => running.Contains(e.Game)).ToArray();

        private static HistoryEntry[] Sorted(IEnumerable<HistoryEntry> entries) => entries.OrderByDescending(e => e.Favourite).ThenByDescending(e => e.Date).ToArray();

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

        public void Rename(DateTime date, string name) => Change(Entries.Select(e => e.Date == date ? e.With(name.Trim(), e.Favourite) : e).ToArray());

        public void Favour(DateTime date, bool favourite) => Change(Sorted(Entries.Select(e => e.Date == date ? e.With(e.Name, favourite) : e)));

        /// <summary>The settings in use for the game do not change.</summary>
        public void Remove(DateTime date) => Change(Entries.Where(e => e.Date != date).ToArray());

        private void Change(HistoryEntry[] entries)
        {
            Entries = entries;
            File.WriteAllLines(_path + ".new", entries.Select(Line));
            File.Delete(_path);
            File.Move(_path + ".new", _path);
        }

        private static string Line(HistoryEntry e) => string.Join(";", new[]
        {
            e.Date.Ticks.ToString(CultureInfo.InvariantCulture) + (e.Favourite ? "*" : ""), Uri.EscapeDataString(e.Game), Uri.EscapeDataString(e.Name), e.Goal.ToString(),
        }.Concat(e.Result.Fields()));

        /// <returns>Null for a damaged line.</returns>
        private static HistoryEntry Parse(string line)
        {
            var parts = line.Split(';');
            try
            {
                return new HistoryEntry
                {
                    Date = new DateTime(long.Parse(parts[0].TrimEnd('*'), CultureInfo.InvariantCulture), DateTimeKind.Utc), Game = Uri.UnescapeDataString(parts[1]), Name = Uri.UnescapeDataString(parts[2]),
                    Goal = Goal.Parse(parts[3]), Result = HeldResult.Parse(parts, 4), Favourite = parts[0].EndsWith("*"),
                };
            }
            catch (Exception ex) when (ex is FormatException || ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException) { return null; }
        }
    }
}
