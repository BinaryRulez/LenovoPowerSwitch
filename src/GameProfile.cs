using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>What the "Auto" mode plays with. Each goes from 0, the lowest, to 1, no limit.</summary>
    internal enum Knob
    {
        /// <summary>Power limits, from the ones of ECO to the ones of balanced, while staying in ECO and its quiet fans.</summary>
        Power,
        GpuClock,
        CpuClock,
    }

    /// <summary>The settings for one trial.</summary>
    internal struct AutoSetup
    {
        /// <summary>ECO or balanced, always a real mode of the PC: the custom one has louder fans.</summary>
        public PowerMode Base;
        /// <summary>0 = power limits of ECO, 1 = the ones of balanced.</summary>
        public double Power;
        /// <summary>0 = no limit.</summary>
        public int GpuMhz, CpuMhz;
    }

    /// <summary>One set of values held until the temperatures were stable.</summary>
    internal sealed class HeldPoint
    {
        /// <summary>Share of the highest FPS that was aimed at. Negative for the factory ECO mode.</summary>
        public double Aim;
        public int Fan;
        public double Fps;
        /// <summary>A temperature was close to the limit of the PC.</summary>
        public bool TooHot;
        public bool IsFactoryEco => Aim < 0;
    }

    /// <summary>
    /// What was learnt about one game, kept in a text file.
    ///
    /// Each knob alone gives a curve: share of the highest FPS for each value. The FPS follow the weakest link, so for a
    /// given share, each knob can go down to the lowest value that still allows it: that is the coolest setup for these
    /// FPS. Only one number is left to look for, the share that the fans can bear.
    /// </summary>
    internal sealed class GameProfile
    {
        public sealed class Curve
        {
            /// <summary>Position of the knob, and share of the highest FPS. In growing order, the last is always 1, 1.</summary>
            public readonly List<KeyValuePair<double, double>> Points = new List<KeyValuePair<double, double>>();
            /// <summary>Between the position of the knob and the FPS, from 0 to 1.</summary>
            public double Correlation;

            /// <summary>The lowest position that gives this share.</summary>
            public double PositionFor(double share)
            {
                double x = 0, y = 0;
                bool first = true;
                foreach (var point in Points)
                {
                    double value = first ? point.Value : Math.Max(y, point.Value); // noise apart, more is never slower
                    if (value >= share - 0.01) return first || value <= y ? point.Key : x + (point.Key - x) * Math.Max(0, Math.Min(1, (share - y) / (value - y)));
                    x = point.Key;
                    y = value;
                    first = false;
                }
                return 1;
            }
        }

        public readonly string Game;
        public PowerMode Base;
        /// <summary>FPS without any limit.</summary>
        public double TopFps;
        /// <summary>Frequencies reached in this game without any limit.</summary>
        public int GpuTop, CpuTop;
        public readonly Dictionary<Knob, Curve> Curves = new Dictionary<Knob, Curve>();
        public readonly List<HeldPoint> Points = new List<HeldPoint>();

        public GameProfile(string game) => Game = game;

        public bool HasCurves => TopFps > 0;

        /// <summary>Below this share, every knob is at its lowest.</summary>
        public double LowestAim => Curves.Count == 0 ? 1 : Curves.Values.Min(c => c.Points[0].Value);

        private double Lowest(Knob knob) => knob == Knob.GpuClock ? 0.55 * GpuTop : Math.Max(1500, 0.45 * CpuTop);

        public AutoSetup Setup(Func<Knob, double> position)
        {
            int Mhz(Knob knob, int top, int step)
            {
                double x = Curves.ContainsKey(knob) || !HasCurves ? position(knob) : 1;
                return x >= 0.995 || top == 0 ? 0 : (int)Math.Round((Lowest(knob) + x * (top - Lowest(knob))) / step) * step;
            }
            return new AutoSetup
            {
                Base = Base,
                Power = Base == PowerMode.Eco ? position(Knob.Power) : 0,
                GpuMhz = Mhz(Knob.GpuClock, GpuTop, 15),
                CpuMhz = Mhz(Knob.CpuClock, CpuTop, 100),
            };
        }

        /// <summary>Everything at its highest.</summary>
        public AutoSetup SetupForAll() => Setup(knob => knob != Knob.Power || Curves.ContainsKey(knob) ? 1 : 0);

        /// <summary>The coolest settings for a share of the highest FPS.</summary>
        public AutoSetup SetupFor(double aim) =>
            aim < 0 ? new AutoSetup { Base = PowerMode.Eco } : Setup(knob => Curves.TryGetValue(knob, out var curve) ? curve.PositionFor(aim) : 0);

        /// <summary>The best result under a fan speed; null when there is none yet.</summary>
        public HeldPoint Best(double fan)
        {
            var allowed = Points.Where(p => !p.TooHot && p.Fan <= fan).ToArray();
            if (allowed.Length == 0) return null;
            double most = allowed.Max(p => p.Fps);
            return allowed.Where(p => p.Fps >= 0.99 * most).OrderBy(p => p.Fan).First();
        }

        /// <summary>What is still unknown: the best share is between these two.</summary>
        public void Bracket(double fan, out double good, out double bad)
        {
            var held = Points.Where(p => !p.IsFactoryEco).ToArray();
            good = held.Where(p => !p.TooHot && p.Fan <= fan).Select(p => p.Aim).DefaultIfEmpty(-1).Max();
            double most = good;
            bad = held.Where(p => (p.TooHot || p.Fan > fan) && p.Aim > most).Select(p => p.Aim).DefaultIfEmpty(2).Min();
        }

        private static string Text(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

        private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

        private static string PathOf(string folder, string game) =>
            Path.Combine(folder, string.Concat(game.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".txt");

        public void Save(string folder)
        {
            Directory.CreateDirectory(folder);
            var lines = new List<string> { "version=1", "base=" + Base, "top=" + Text(TopFps), "gpu=" + GpuTop, "cpu=" + CpuTop };
            foreach (var pair in Curves)
                lines.Add("curve=" + pair.Key + ";" + Text(pair.Value.Correlation) + ";" + string.Join(";", pair.Value.Points.Select(p => Text(p.Key) + ":" + Text(p.Value))));
            foreach (var p in Points) lines.Add("point=" + Text(p.Aim) + ";" + p.Fan + ";" + Text(p.Fps) + ";" + (p.TooHot ? 1 : 0));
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
                    string value = line.Substring(equal + 1);
                    var parts = value.Split(';');
                    switch (line.Substring(0, equal))
                    {
                        case "base": profile.Base = (PowerMode)Enum.Parse(typeof(PowerMode), value); break;
                        case "top": profile.TopFps = Number(value); break;
                        case "gpu": profile.GpuTop = int.Parse(value); break;
                        case "cpu": profile.CpuTop = int.Parse(value); break;
                        case "curve":
                            var curve = new Curve { Correlation = Number(parts[1]) };
                            curve.Points.AddRange(parts.Skip(2).Select(p => p.Split(':')).Select(p => new KeyValuePair<double, double>(Number(p[0]), Number(p[1]))));
                            if (curve.Points.Count > 0) profile.Curves[(Knob)Enum.Parse(typeof(Knob), parts[0])] = curve;
                            break;
                        case "point":
                            profile.Points.Add(new HeldPoint { Aim = Number(parts[0]), Fan = int.Parse(parts[1]), Fps = Number(parts[2]), TooHot = parts[3] == "1" });
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException) { return null; }
            return profile.Base == PowerMode.Eco || profile.Base == PowerMode.Balanced ? profile : null;
        }
    }
}
