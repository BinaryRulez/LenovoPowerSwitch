using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>What "Optimiser" plays with.</summary>
    internal enum Knob
    {
        GpuClock,
        GpuPower,
        GpuDynamicBoost,
        GpuOffset,
        GpuToCpu,
        CpuInGame,
        /// <summary>Sustained power of the processor; its boost and its peak follow.</summary>
        CpuAlone,
    }

    internal static class Knobs
    {
        public static readonly Knob[] All = (Knob[])Enum.GetValues(typeof(Knob));

        /// <summary>The limit of the firmware; null for the frequency of the graphics card.</summary>
        public static PowerLimit? Limit(this Knob knob)
        {
            switch (knob)
            {
                case Knob.GpuPower: return PowerLimit.GpuPower;
                case Knob.GpuDynamicBoost: return PowerLimit.GpuDynamicBoost;
                case Knob.GpuOffset: return PowerLimit.GpuOffsetOnMains;
                case Knob.GpuToCpu: return PowerLimit.GpuToCpu;
                case Knob.CpuInGame: return PowerLimit.CpuInGame;
                case Knob.CpuAlone: return PowerLimit.CpuSustained;
                default: return null;
            }
        }
    }

    /// <summary>The effect of one value, the other knobs being at their starting values.</summary>
    internal struct Trial
    {
        public int Value;
        /// <summary>1 = the FPS of the starting values.</summary>
        public double Share;
        /// <summary>Degrees more than with the starting values.</summary>
        public double Cpu, Gpu;
    }

    /// <summary>Settings held until the temperatures were stable.</summary>
    internal sealed class HeldResult
    {
        public Dictionary<Knob, int> Values = new Dictionary<Knob, int>();
        /// <summary>0 when the user has changed the settings since.</summary>
        public double Fps;
        public double Cpu, Gpu;
        public int Rpm;
        /// <summary>The settings to apply. Power is never null.</summary>
        public Dictionary<PowerLimit, int> Power;
        public int GpuMhz;

        /// <summary>For a line of a text file.</summary>
        public IEnumerable<string> Fields()
        {
            string Text(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
            return new[] { Text(Fps), Rpm.ToString(CultureInfo.InvariantCulture), Text(Cpu), Text(Gpu), GpuMhz.ToString(CultureInfo.InvariantCulture) }.Concat(Power.Select(p => p.Key + ":" + p.Value));
        }

        /// <param name="first">Where the fields start.</param>
        public static HeldResult Parse(string[] parts, int first)
        {
            double Number(int i) => double.Parse(parts[first + i], CultureInfo.InvariantCulture);
            return new HeldResult
            {
                Fps = Number(0), Rpm = int.Parse(parts[first + 1]), Cpu = Number(2), Gpu = Number(3), GpuMhz = int.Parse(parts[first + 4]),
                Power = parts.Skip(first + 5).Select(p => p.Split(':')).ToDictionary(p => (PowerLimit)Enum.Parse(typeof(PowerLimit), p[0]), p => int.Parse(p[1])),
            };
        }
    }

    /// <summary>
    /// What was learnt about one game, kept in a text file: the effect of each knob, measured one at a time, and the best
    /// settings found for each fan level.
    /// </summary>
    internal sealed class GameProfile
    {
        public readonly string Game;
        /// <summary>FPS with the starting values.</summary>
        public double BaseFps;
        /// <summary>Frequency reached by the graphics card in this game without any limit; 0 when unknown.</summary>
        public int GpuTop;
        /// <summary>For each knob, in growing order of its values. The starting value is one of them, with a share of 1.</summary>
        public readonly Dictionary<Knob, List<Trial>> Trials = new Dictionary<Knob, List<Trial>>();
        public readonly Dictionary<Knob, int> Start = new Dictionary<Knob, int>();
        public readonly Dictionary<int, HeldResult> Results = new Dictionary<int, HeldResult>();

        /// <summary>The slowest fan level that this game allows, whatever the settings; 0 when none has failed.</summary>
        public int Lowest;

        public GameProfile(string game) => Game = game;

        public bool Learnt => BaseFps > 0;

        /// <summary>The settings for a fan level: its own, or the ones of a slower one, which are cool enough. Null for none.</summary>
        public HeldResult For(int level)
        {
            for (level = Math.Max(level, Lowest); level > 0; level--) if (Results.TryGetValue(level, out var result)) return result;
            return null;
        }

        /// <summary>The slower levels cannot be held: their settings would only waste FPS.</summary>
        public void Forbid(int belowLevel)
        {
            Lowest = belowLevel;
            foreach (int level in Results.Keys.Where(l => l < belowLevel).ToArray()) Results.Remove(level);
        }

        /// <summary>The effect of any value between the ones tried.</summary>
        public Trial Effect(Knob knob, int value)
        {
            var trials = Trials[knob];
            if (value <= trials[0].Value) return trials[0];
            for (int i = 1; i < trials.Count; i++)
            {
                if (value > trials[i].Value) continue;
                Trial a = trials[i - 1], b = trials[i];
                double x = (value - a.Value) / (double)(b.Value - a.Value);
                return new Trial { Value = value, Share = a.Share + x * (b.Share - a.Share), Cpu = a.Cpu + x * (b.Cpu - a.Cpu), Gpu = a.Gpu + x * (b.Gpu - a.Gpu) };
            }
            return trials[trials.Count - 1];
        }

        private static string Text(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

        private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

        private static string PathOf(string folder, string game) =>
            Path.Combine(folder, string.Concat(game.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".txt");

        public void Save(string folder)
        {
            Directory.CreateDirectory(folder);
            var lines = new List<string> { "version=2", "fps=" + Text(BaseFps), "gpu=" + GpuTop, "lowest=" + Lowest };
            foreach (var pair in Trials)
                lines.Add("knob=" + pair.Key + ";" + Start[pair.Key] + ";" + string.Join(";", pair.Value.Select(t => t.Value + ":" + Text(t.Share) + ":" + Text(t.Cpu) + ":" + Text(t.Gpu))));
            foreach (var pair in Results) lines.Add("level=" + pair.Key + ";" + string.Join(";", pair.Value.Fields()));
            string path = PathOf(folder, Game);
            File.WriteAllLines(path + ".new", lines);
            File.Delete(path);
            File.Move(path + ".new", path);
        }

        /// <returns>Null when nothing is known, or when the file is damaged.</returns>
        public static GameProfile Load(string folder, string game)
        {
            string path = PathOf(folder, game);
            if (!File.Exists(path)) return null;
            var profile = new GameProfile(game);
            try
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    int equal = line.IndexOf('=');
                    if (equal < 0) continue;
                    var parts = line.Substring(equal + 1).Split(';');
                    switch (line.Substring(0, equal))
                    {
                        case "version": if (parts[0] != "2") return null; break;
                        case "fps": profile.BaseFps = Number(parts[0]); break;
                        case "gpu": profile.GpuTop = int.Parse(parts[0]); break;
                        case "lowest": profile.Lowest = Math.Max(0, Math.Min(FanTable.Levels, int.Parse(parts[0]))); break;
                        case "knob":
                            var knob = (Knob)Enum.Parse(typeof(Knob), parts[0]);
                            profile.Start[knob] = int.Parse(parts[1]);
                            profile.Trials[knob] = parts.Skip(2).Select(p => p.Split(':'))
                                .Select(p => new Trial { Value = int.Parse(p[0]), Share = Number(p[1]), Cpu = Number(p[2]), Gpu = Number(p[3]) }).ToList();
                            break;
                        case "level":
                            profile.Results[int.Parse(parts[0])] = HeldResult.Parse(parts, 1);
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException) { return null; }
            return profile;
        }
    }
}
