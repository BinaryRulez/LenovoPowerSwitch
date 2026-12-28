using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>What is measured each second.</summary>
    internal struct Sample
    {
        public double Fps;
        public int Cpu, Gpu, Fan;
        public int? GpuMhz;
    }

    /// <summary>
    /// Looks for the most FPS with a fan speed as the only target, in a scene that does not change:
    /// 1. each knob alone, to measure its effect on the FPS and on the temperatures;
    /// 2. from these effects, the settings that should give the most FPS below the temperatures at which the fans speed up;
    /// 3. these settings are held until the PC is stable, the forecast is corrected with the result, and so on.
    /// This class only decides, from one sample per second; TargetControl applies the settings.
    /// </summary>
    internal sealed class Optimizer
    {
        private const int Settle = 14, Count = 24, ReferenceSettle = 14, ReferenceCount = 14, HoldLeast = 55, HoldMost = 130, Holds = 7;
        private const double Noise = 0.015, Worth = 0.01;

        private readonly IReadOnlyList<PowerRange> _ranges;
        private readonly Dictionary<PowerLimit, int> _power;
        private readonly IReadOnlyList<FanCurve> _curves;
        private readonly int[] _ladder;
        private readonly int _level, _highest, _most;
        private readonly IEnumerator<bool> _lesson;
        private Sample _now;
        private bool _interrupted;
        private int _planned, _done;

        /// <param name="profile">What is already known about the game; completed on the way.</param>
        /// <param name="power">The limits that are not tried keep these values.</param>
        /// <param name="highest">The fastest fan level to fall back to when the one asked for cannot be held.</param>
        /// <param name="most">The highest temperature wanted; 0 for no limit.</param>
        public Optimizer(GameProfile profile, IReadOnlyList<PowerRange> ranges, Dictionary<PowerLimit, int> power, IReadOnlyList<FanCurve> curves, int[] ladder, int level, int highest, int most)
        {
            Profile = profile;
            _ranges = ranges;
            _power = power;
            _curves = curves;
            _ladder = ladder;
            _level = level;
            _highest = highest;
            _most = most;
            _lesson = Lesson().GetEnumerator();
            Wanted(Factory());
            _planned = Learning() + 3 * HoldLeast;
        }

        public GameProfile Profile { get; private set; }

        // The settings to apply now.
        public Dictionary<PowerLimit, int> Power { get; private set; }
        public int GpuMhz { get; private set; }

        /// <summary>Set by the caller: the driver of the graphics card refuses a frequency limit.</summary>
        public bool CardRefuses { get; set; }

        public string Step { get; private set; } = "";
        /// <summary>From 0 to 1.</summary>
        public double Progress { get; private set; }
        public int SecondsLeft => Math.Max(10, _planned - _done);
        /// <summary>For the user, at the end; null when all went well.</summary>
        public string Message { get; private set; }

        /// <summary>The game is not in front: what was being measured starts again.</summary>
        public void Interrupt() => _interrupted = true;

        /// <returns>False at the end.</returns>
        public bool Add(Sample sample)
        {
            _now = sample;
            _done++;
            bool goesOn = _lesson.MoveNext();
            // More trials than planned: it waits rather than going back.
            Progress = Math.Max(Progress, Math.Min(0.99, _done / (double)Math.Max(_planned, _done + 10)));
            return goesOn;
        }

        private PowerRange Range(PowerLimit limit) => _ranges.FirstOrDefault(r => r.Limit == limit);

        /// <summary>Where it starts from: the graphics card of balanced and the processor of ECO, which heats much less.</summary>
        private Dictionary<Knob, int> Factory()
        {
            var values = new Dictionary<Knob, int> { [Knob.GpuClock] = Profile.GpuTop };
            foreach (var knob in Knobs.All)
            {
                var limit = knob.Limit();
                if (limit == null) continue;
                var range = Range(limit.Value);
                if (range != null && range.Factory.TryGetValue(knob >= Knob.CpuInGame ? PowerMode.Eco : PowerMode.Balanced, out int value)) values[knob] = range.Snap(value);
            }
            return values;
        }

        /// <summary>The values tried for a knob, apart from the starting one.</summary>
        private int[] ToTry(Knob knob, int start)
        {
            if (knob == Knob.GpuClock) return Profile.GpuTop == 0 ? new int[0] : new[] { Round(0.85 * Profile.GpuTop), Round(0.7 * Profile.GpuTop), Round(0.55 * Profile.GpuTop) };
            var range = Range(knob.Limit().Value);
            int balanced = range.Factory[PowerMode.Balanced], eco = range.Factory[PowerMode.Eco], performance = range.Factory.TryGetValue(PowerMode.Performance, out int p) ? p : balanced;
            var values = knob == Knob.GpuPower ? new[] { eco, (balanced + performance) / 2 }
                : knob == Knob.GpuDynamicBoost ? new[] { Math.Max(eco, performance) }
                : knob >= Knob.CpuInGame ? new[] { range.Min, balanced } : new[] { eco };
            return values.Select(range.Snap).Where(v => v != start).Distinct().ToArray();
        }

        private static int Round(double mhz) => (int)Math.Round(mhz / 15) * 15;

        /// <summary>Seconds of the first part.</summary>
        private int Learning() => 30 + ReferenceSettle + ReferenceCount
            + Knobs.All.Where(k => k == Knob.GpuClock || Factory().ContainsKey(k)).Sum(k => (k == Knob.GpuClock ? 3 : ToTry(k, Factory()[k]).Length) * (Settle + Count) + ReferenceSettle + ReferenceCount);

        private void Wanted(Dictionary<Knob, int> values)
        {
            var power = new Dictionary<PowerLimit, int>(_power);
            foreach (var pair in values)
            {
                if (!(pair.Key.Limit() is PowerLimit limit)) continue;
                power[limit] = pair.Value;
                if (pair.Key != Knob.CpuAlone) continue;
                if (Range(PowerLimit.CpuBoost) is PowerRange boost) power[PowerLimit.CpuBoost] = boost.Snap(pair.Value + 10); // as ECO does
                if (Range(PowerLimit.CpuPeak) is PowerRange peak) power[PowerLimit.CpuPeak] = peak.Snap(pair.Value + 20);
            }
            Power = power;
            int mhz = values.TryGetValue(Knob.GpuClock, out int clock) ? clock : 0;
            GpuMhz = CardRefuses || mhz >= Profile.GpuTop ? 0 : mhz;
        }

        private sealed class Measure
        {
            public double Fps, Cpu, Gpu, Mhz;
        }

        private int _tooHot;

        /// <summary>Clearly too hot for a trial: no need to insist.</summary>
        private bool TooHot => (_tooHot = _now.Cpu >= HeatLimits.HardCpu + 1 || _now.Gpu >= HeatLimits.HardGpu ? _tooHot + 1 : 0) >= 4;

        /// <summary>The FPS over the whole count, and the temperatures at its end. Starts again when the game was left meanwhile.</summary>
        private IEnumerable<bool> Take(int settle, int count, Measure result)
        {
            _interrupted = false;
            _tooHot = 0;
            var samples = new List<Sample>();
            for (int second = 1; second <= settle + count; second++)
            {
                yield return true;
                if (_interrupted)
                {
                    _interrupted = false;
                    samples.Clear();
                    second = 0;
                    continue;
                }
                if (second <= settle) continue;
                samples.Add(_now);
                if (TooHot) break;
            }
            result.Fps = samples.Average(s => s.Fps);
            result.Mhz = samples.Average(s => s.GpuMhz ?? 0);
            var end = samples.Skip(Math.Max(0, samples.Count - 8)).ToArray();
            result.Cpu = end.Average(s => s.Cpu);
            result.Gpu = end.Average(s => s.Gpu);
        }

        private IEnumerable<bool> Lesson()
        {
            var start = Factory();
            var anchor = new Measure();
            if (Profile.Learnt)
            {
                _planned = 50 + 3 * HoldLeast;
                Step = "Vérification de ce qui est déjà connu";
                Wanted(Profile.Start);
                foreach (bool _ in Take(30, 20, anchor)) yield return true;
                // Another scene or another graphics quality: from the beginning.
                if (Math.Abs(anchor.Fps / Profile.BaseFps - 1) > 0.08) Profile = new GameProfile(Profile.Game);
                else start = Profile.Start;
            }
            if (!Profile.Learnt)
            {
                Progress = 0;
                _planned = _done + Learning() + 3 * HoldLeast;
                foreach (bool _ in Learn(start, anchor)) yield return true;
            }
            if (Profile.Trials.Values.All(t => t.Max(x => x.Share) - t.Min(x => x.Share) < 2 * Noise))
                Message = "Aucun réglage ne change les FPS : V-Sync ou une limite de FPS est sans doute active dans le jeu.";
            foreach (bool _ in Search(start, anchor)) yield return true;
        }

        private IEnumerable<bool> Learn(Dictionary<Knob, int> start, Measure before)
        {
            Step = "Mesure de départ";
            Wanted(start);
            foreach (bool _ in Take(30 + ReferenceSettle, ReferenceCount, before)) yield return true;
            Profile.GpuTop = Round(before.Mhz);
            start[Knob.GpuClock] = Profile.GpuTop;
            double fps = before.Fps;
            var learnt = new Dictionary<Knob, List<Trial>>();
            // The processor first: the graphics card can only show its effects when it does not wait for the processor.
            foreach (var knob in Knobs.All.Where(start.ContainsKey).OrderBy(k => k >= Knob.CpuInGame ? 0 : 1))
            {
                var trials = new List<Trial> { new Trial { Value = start[knob], Share = 1 } };
                var results = new List<KeyValuePair<int, Measure>>();
                var values = ToTry(knob, start[knob]);
                if (values.Length == 0) continue;
                foreach (int value in values)
                {
                    Step = "Effet de : " + TargetPanel.NameOf(knob);
                    Wanted(new Dictionary<Knob, int>(start) { [knob] = value });
                    var result = new Measure();
                    foreach (bool _ in Take(Settle, Count, result)) yield return true;
                    // A driver that says yes and does nothing.
                    if (knob == Knob.GpuClock && result.Mhz > 1.1 * value) CardRefuses = true;
                    if (knob == Knob.GpuClock && CardRefuses) break;
                    results.Add(new KeyValuePair<int, Measure>(value, result));
                }
                var old = new Dictionary<Knob, int>(start);
                if (knob >= Knob.CpuInGame)
                {
                    // This much power is enough, and less would be the limit of the game.
                    double most = results.Max(r => r.Value.Fps);
                    if (most > 1.03 * before.Fps) start[knob] = results.Where(r => r.Value.Fps > 0.99 * most).Min(r => r.Key);
                }
                // The scene may have changed a little meanwhile: compared with the mean of before and after.
                Step = "Mesure de référence";
                Wanted(start);
                var after = new Measure();
                foreach (bool _ in Take(ReferenceSettle, ReferenceCount, after)) yield return true;
                if (knob == Knob.GpuClock && CardRefuses) continue;
                if (start[knob] != old[knob])
                {
                    results.RemoveAll(r => r.Key == start[knob]);
                    results.Add(new KeyValuePair<int, Measure>(old[knob], new Measure { Fps = before.Fps, Cpu = before.Cpu, Gpu = before.Gpu }));
                    trials[0] = new Trial { Value = start[knob], Share = 1 };
                    before.Fps = after.Fps;
                    before.Cpu = after.Cpu;
                    before.Gpu = after.Gpu;
                    fps = after.Fps;
                }
                foreach (var pair in results)
                {
                    double share = pair.Value.Fps / ((before.Fps + after.Fps) / 2), cpu = Heat(pair.Value.Cpu - (before.Cpu + after.Cpu) / 2), gpu = Heat(pair.Value.Gpu - (before.Gpu + after.Gpu) / 2);
                    // A chip with less power is never hotter: that would only be heat left by the previous trial.
                    if (knob >= Knob.CpuInGame) cpu = pair.Key < start[knob] ? Math.Min(0, cpu) : Math.Max(0, cpu);
                    else if (knob != Knob.GpuToCpu) gpu = pair.Key < start[knob] ? Math.Min(0, gpu) : Math.Max(0, gpu);
                    trials.Add(new Trial { Value = pair.Key, Share = Math.Abs(share - 1) < Noise ? 1 : share, Cpu = cpu, Gpu = gpu });
                }
                learnt[knob] = trials.OrderBy(t => t.Value).ToList();
                before.Fps = after.Fps;
                before.Cpu = after.Cpu;
                before.Gpu = after.Gpu;
            }
            foreach (var pair in learnt) Profile.Trials[pair.Key] = pair.Value;
            foreach (var pair in start) Profile.Start[pair.Key] = pair.Value;
            Profile.BaseFps = fps;
        }

        private static double Heat(double degrees) => Math.Abs(degrees) < 0.8 ? 0 : degrees;

        /// <summary>The most FPS for the level asked for or, when no settings can hold it, for the slowest one that can be held.</summary>
        private IEnumerable<bool> Search(Dictionary<Knob, int> values, Measure measured)
        {
            const int Patience = 4;
            var all = new List<HeldResult>();
            HeldResult best = null;
            int level = _level, most = _most;
            while (true)
            {
                HeatLimits quietBelow = HeatLimits.For(_curves, level), allowed = quietBelow.AtMost(most);
                var limits = new[] { allowed.Cpu, allowed.Gpu };
                double tooFast = HeatLimits.TooFast(_ladder, level);
                // What was tried for a slower level may be good for this one.
                best = all.Where(held => allowed.Allow(held.Cpu, held.Gpu) && held.Rpm <= tooFast).OrderByDescending(held => held.Fps).FirstOrDefault();
                for (int hold = 1; hold <= Holds && (best != null || hold <= Patience); hold++)
                {
                    var next = Forecast(values, measured, limits, out double fps, out bool possible);
                    if (!possible && all.Count > 0) break; // forecast from a stable result: even the coolest settings are too hot
                    if (all.Any(held => next.All(p => held.Values[p.Key] == p.Value))) break;
                    if (best != null && fps < (1 + Worth) * best.Fps) break;
                    // Fans that have sped up only slow down several degrees lower: this trial must not pay for the previous one.
                    if (_now.Fan > tooFast)
                    {
                        Step = "Refroidissement";
                        Wanted(next.ToDictionary(p => p.Key, p => p.Key.Limit() is PowerLimit limit ? Range(limit).Min : Target.LowestGpuMhz));
                        for (int second = 0; second < 90 && _now.Fan > tooFast; second++) yield return true;
                    }
                    Step = "Essai " + (all.Count + 1) + " à " + SwitchForm.Rpm(_ladder[level - 1]) + (most > 0 ? ", " + most + " °C" : "") + (possible ? " : " + Math.Round(fps) + " FPS espérés" : " : le moins chaud possible");
                    _planned = Math.Max(_planned, _done + HoldLeast);
                    Wanted(next);
                    var result = new Measure();
                    double rpm = 0;
                    foreach (bool _ in Hold(result, value => rpm = value)) yield return true;
                    var held = new HeldResult { Values = next, Fps = result.Fps, Cpu = result.Cpu, Gpu = result.Gpu, Rpm = (int)Math.Round(rpm), Power = Power, GpuMhz = GpuMhz };
                    all.Add(held);
                    bool cool = allowed.Allow(held.Cpu, held.Gpu), quiet = rpm <= tooFast;
                    if (cool && quiet && (best == null || held.Fps > best.Fps)) best = held;
                    // The fans are faster than the temperatures say: lower ones are needed.
                    if (cool && !quiet)
                    {
                        limits[0] = (int)Math.Min(limits[0], result.Cpu + 1) - 1;
                        limits[1] = (int)Math.Min(limits[1], result.Gpu + 1) - 1;
                    }
                    values = next;
                    measured = result;
                }
                if (best != null) break;
                // Only the temperature is impossible: the lowest one that was reached, then the most FPS with it.
                var quietOnes = all.Where(held => quietBelow.Allow(held.Cpu, held.Gpu) && held.Rpm <= tooFast).Select(held => Math.Max(held.Cpu, held.Gpu)).ToArray();
                if (most > 0 && quietOnes.Length > 0) most = Math.Max(most + 1, (int)Math.Ceiling(quietOnes.Min()) + 1);
                else if (level >= _highest) break;
                else level++;
            }
            if (best == null)
            {
                Message = "Trop chaud, même au minimum. Baisse la qualité graphique.";
                var limits = HeatLimits.For(_curves, level);
                best = all.OrderBy(held => Math.Max(0, held.Cpu - limits.Cpu) + Math.Max(0, held.Gpu - limits.Gpu)).First();
            }
            if (level > _level) Profile.Forbid(level);
            else if (Profile.Lowest > level) Profile.Lowest = 0; // it was only too hot that day
            if (_most > 0) best.Held = most;
            Profile.Results[new Goal(level, _most)] = best;
            // Faster fans with fewer FPS would make no sense: another try, on another day.
            foreach (var faster in Profile.Results.Keys.Where(l => l.Level > level && l.Most == _most && Profile.Results[l].Fps > 0 && Profile.Results[l].Fps < best.Fps).ToArray())
                Profile.Results.Remove(faster);
        }

        /// <summary>The FPS to expect within other limits, without trying: from what was learnt, and from a result close to it.</summary>
        /// <returns>Null when even the coolest settings would be too hot, or when too little is known.</returns>
        public static double? Estimate(GameProfile profile, IReadOnlyList<PowerRange> ranges, HeldResult from, HeatLimits limits)
        {
            if (!profile.Learnt || from.Fps == 0) return null;
            var known = new Dictionary<Knob, int>();
            foreach (var knob in profile.Trials.Keys)
                if (!(knob.Limit() is PowerLimit limit)) known[knob] = from.GpuMhz == 0 ? profile.GpuTop : from.GpuMhz;
                else if (from.Power.TryGetValue(limit, out int value)) known[knob] = value;
                else return null;
            var optimizer = new Optimizer(profile, ranges, new Dictionary<PowerLimit, int>(), new FanCurve[0], new int[0], 1, 1, 0);
            optimizer.Forecast(known, new Measure { Fps = from.Fps, Cpu = from.Cpu, Gpu = from.Gpu }, new[] { limits.Cpu, limits.Gpu }, out double fps, out bool possible);
            return possible ? fps : (double?)null;
        }

        /// <summary>The best combination according to the effects measured, starting from settings whose result is known.</summary>
        /// <param name="possible">False when even the coolest one is above the limits.</param>
        private Dictionary<Knob, int> Forecast(Dictionary<Knob, int> known, Measure measured, int[] limits, out double fps, out bool possible)
        {
            const double Margin = 1, Slowly = 1.25; // the effects on heat were measured before everything was warm
            var knobs = Profile.Trials.Keys.OrderBy(k => k).ToArray(); // the frequency of the card first
            var choices = knobs.Select(knob =>
            {
                var trials = Profile.Trials[knob];
                int low = trials[0].Value, high = trials[trials.Count - 1].Value, parts = knob == Knob.GpuClock ? 24 : trials.Count > 2 ? 12 : 2;
                var range = knob.Limit() is PowerLimit limit ? Range(limit) : null;
                var from = Profile.Effect(knob, known[knob]);
                return Enumerable.Range(0, parts + 1).Select(i => low + (high - low) * i / parts).Select(v => range == null ? v >= high ? high : Round(v) : range.Snap(v))
                    .Concat(new[] { known[knob], Profile.Start[knob] }).Distinct().Select(v =>
                    {
                        var effect = Profile.Effect(knob, v);
                        return new Trial { Value = v, Share = effect.Share, Cpu = Slowly * (effect.Cpu - from.Cpu), Gpu = Slowly * (effect.Gpu - from.Gpu) };
                    }).ToArray();
            }).ToArray();

            // The frequency of the card is the surest way to slow it down. Its power limits only move to give it more.
            int clock = Array.IndexOf(knobs, Knob.GpuClock);
            var at = new int[knobs.Length];
            bool Allowed(int knob, Trial choice) => clock < 0 || knobs[knob] == Knob.GpuClock || knobs[knob] >= Knob.CpuInGame || choice.Value == Profile.Start[knobs[knob]]
                || at[clock] >= Profile.GpuTop && choice.Share >= 1;

            // The FPS are the ones of the slower of the two chips. A processor that has no effect is never the slower one.
            double card = 1, processor = 1;
            foreach (var knob in knobs)
                if (knob >= Knob.CpuInGame) processor *= Profile.Effect(knob, known[knob]).Share;
                else card *= Profile.Effect(knob, known[knob]).Share;
            double unit = measured.Fps / (processor < 1 ? Math.Min(card, processor) : card);

            var best = new int[knobs.Length];
            double top = double.MinValue, topFps = 0;
            bool within = false;
            void Look(int knob, double ofCard, double ofProcessor, double cpu, double gpu, int moved)
            {
                if (knob == knobs.Length)
                {
                    double excess = Math.Max(0, cpu - limits[0] + Margin) + Math.Max(0, gpu - limits[1] + Margin), expected = unit * (ofProcessor < 1 ? Math.Min(ofCard, ofProcessor) : ofCard);
                    double score = expected - 0.02 * (cpu + gpu) - 0.05 * moved - 1000 * excess; // nothing moves without a reason
                    if (score <= top) return;
                    top = score;
                    topFps = expected;
                    within = cpu <= limits[0] && gpu <= limits[1];
                    Array.Copy(at, best, at.Length);
                    return;
                }
                foreach (var choice in choices[knob])
                {
                    if (!Allowed(knob, choice)) continue;
                    at[knob] = choice.Value;
                    bool isProcessor = knobs[knob] >= Knob.CpuInGame;
                    Look(knob + 1, isProcessor ? ofCard : ofCard * choice.Share, isProcessor ? ofProcessor * choice.Share : ofProcessor,
                        cpu + choice.Cpu, gpu + choice.Gpu, choice.Value == Profile.Start[knobs[knob]] ? moved : moved + 1);
                }
            }
            Look(0, 1, 1, measured.Cpu, measured.Gpu, 0);
            fps = topFps;
            possible = within;
            var values = new Dictionary<Knob, int>(known);
            for (int i = 0; i < knobs.Length; i++) values[knobs[i]] = best[i];
            return values;
        }

        /// <summary>Keeps the settings until the temperatures and the fans are stable.</summary>
        private IEnumerable<bool> Hold(Measure result, Action<double> rpm)
        {
            const int Window = 24;
            _interrupted = false;
            _tooHot = 0;
            var last = new Queue<Sample>();
            for (int second = 1; second <= HoldMost; second++)
            {
                yield return true;
                if (_interrupted)
                {
                    _interrupted = false;
                    last.Clear();
                    second = Math.Min(second, HoldLeast / 2); // it has cooled down
                    continue;
                }
                last.Enqueue(_now);
                if (last.Count > Window) last.Dequeue();
                if (TooHot) break;
                if (last.Count < Window) continue;
                if (second >= HoldLeast && Math.Abs(Trend(last, s => (s.Cpu + s.Gpu) / 2.0)) < 0.6 && Math.Abs(Trend(last, s => s.Fan)) < 60) break;
            }
            var end = last.Skip(last.Count / 2).ToArray();
            result.Fps = last.Average(s => s.Fps);
            result.Cpu = end.Average(s => s.Cpu);
            result.Gpu = end.Average(s => s.Gpu);
            if (_tooHot >= 4) // stopped while it was still getting hotter
            {
                result.Cpu += 2;
                result.Gpu += 2;
            }
            rpm(end.Average(s => s.Fan));
        }

        /// <summary>Second half compared with the first one.</summary>
        private static double Trend(Queue<Sample> values, Func<Sample, double> of) =>
            values.Skip(values.Count / 2).Average(of) - values.Take(values.Count / 2).Average(of);
    }
}
