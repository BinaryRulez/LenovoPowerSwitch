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
        private readonly HeatLimits _limits;
        private readonly double _tooFast;
        private readonly int _level;
        private readonly IEnumerator<bool> _lesson;
        private Sample _now;
        private bool _interrupted;
        private int _planned, _done;

        /// <param name="profile">What is already known about the game; completed on the way.</param>
        /// <param name="power">The limits that are not tried keep these values.</param>
        /// <param name="tooFast">The fan speed that shows that the level is exceeded.</param>
        public Optimizer(GameProfile profile, IReadOnlyList<PowerRange> ranges, Dictionary<PowerLimit, int> power, HeatLimits limits, int level, double tooFast)
        {
            Profile = profile;
            _ranges = ranges;
            _power = power;
            _limits = limits;
            _level = level;
            _tooFast = tooFast;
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
        public double Progress => Math.Min(0.99, _done / (double)Math.Max(_planned, _done + 10));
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
            return _lesson.MoveNext();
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

        private IEnumerable<bool> Search(Dictionary<Knob, int> values, Measure measured)
        {
            HeldResult best = null, coolest = null;
            var tried = new List<Dictionary<Knob, int>>();
            var limits = new[] { _limits.Cpu, _limits.Gpu };
            for (int hold = 1; hold <= Holds; hold++)
            {
                var next = Forecast(values, measured, limits, out double fps);
                if (tried.Any(t => next.All(p => t[p.Key] == p.Value))) break;
                if (best != null && fps < (1 + Worth) * best.Fps) break;
                tried.Add(next);
                // Fans that have sped up only slow down several degrees lower: this trial must not pay for the previous one.
                if (_now.Fan > _tooFast)
                {
                    Step = "Refroidissement";
                    Wanted(next.ToDictionary(p => p.Key, p => p.Key.Limit() is PowerLimit limit ? Range(limit).Min : Target.LowestGpuMhz));
                    for (int second = 0; second < 90 && _now.Fan > _tooFast; second++) yield return true;
                }
                Step = "Essai " + hold + " : " + Math.Round(fps) + " FPS espérés";
                _planned = Math.Max(_planned, _done + HoldLeast);
                Wanted(next);
                var result = new Measure();
                double rpm = 0;
                foreach (bool _ in Hold(result, value => rpm = value)) yield return true;
                var held = new HeldResult { Values = next, Fps = result.Fps, Cpu = result.Cpu, Gpu = result.Gpu, Rpm = (int)Math.Round(rpm), Power = Power, GpuMhz = GpuMhz };
                bool cool = result.Cpu <= _limits.Cpu + 0.5 && result.Gpu <= _limits.Gpu + 0.5, quiet = rpm <= _tooFast;
                if (cool && quiet && (best == null || held.Fps > best.Fps)) best = held;
                if (coolest == null || Excess(held) < Excess(coolest)) coolest = held;
                // The fans are faster than the temperatures say: lower ones are needed.
                if (cool && !quiet)
                {
                    limits[0] = (int)Math.Min(limits[0], result.Cpu + 1) - 1;
                    limits[1] = (int)Math.Min(limits[1], result.Gpu + 1) - 1;
                }
                values = next;
                measured = result;
            }
            if (best == null) Message = "Aucun réglage ne tient ce ventilateur dans ce jeu. Monte le ventilateur ou baisse la qualité graphique.";
            Profile.Results[_level] = best ?? coolest;
            // Faster fans with fewer FPS would make no sense: another try, on another day.
            foreach (int level in Profile.Results.Keys.Where(l => l > _level && Profile.Results[l].Fps > 0 && Profile.Results[l].Fps < Profile.Results[_level].Fps).ToArray())
                Profile.Results.Remove(level);
        }

        private double Excess(HeldResult held) => Math.Max(0, held.Cpu - _limits.Cpu) + Math.Max(0, held.Gpu - _limits.Gpu);

        /// <summary>The best combination according to the effects measured, starting from settings whose result is known.</summary>
        private Dictionary<Knob, int> Forecast(Dictionary<Knob, int> known, Measure measured, int[] limits, out double fps)
        {
            const double Margin = 1, Slowly = 1.25; // the effects on heat were measured before everything was warm
            var knobs = Profile.Trials.Keys.OrderBy(k => k).ToArray(); // the frequency of the card first
            var choices = knobs.Select(knob =>
            {
                var trials = Profile.Trials[knob];
                int low = trials[0].Value, high = trials[trials.Count - 1].Value, parts = trials.Count > 2 ? 12 : 2;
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
            void Look(int knob, double ofCard, double ofProcessor, double cpu, double gpu, int moved)
            {
                if (knob == knobs.Length)
                {
                    double excess = Math.Max(0, cpu - limits[0] + Margin) + Math.Max(0, gpu - limits[1] + Margin), expected = unit * (ofProcessor < 1 ? Math.Min(ofCard, ofProcessor) : ofCard);
                    double score = expected - 0.02 * (cpu + gpu) - 0.05 * moved - 1000 * excess; // nothing moves without a reason
                    if (score <= top) return;
                    top = score;
                    topFps = expected;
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
            rpm(end.Average(s => s.Fan));
        }

        /// <summary>Second half compared with the first one.</summary>
        private static double Trend(Queue<Sample> values, Func<Sample, double> of) =>
            values.Skip(values.Count / 2).Average(of) - values.Take(values.Count / 2).Average(of);
    }
}
