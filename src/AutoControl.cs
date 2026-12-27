using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LenovoPowerSwitch
{
    /// <summary>What the "Auto" mode does right now, for the window.</summary>
    internal sealed class AutoStatus
    {
        public sealed class Effect
        {
            public Knob Knob;
            public double Correlation;
            /// <summary>FPS lost when it goes from its highest to its lowest.</summary>
            public double Fps;
        }

        /// <summary>Waiting for mains power.</summary>
        public bool Paused;
        public bool Learning;
        /// <summary>Learning, but the game is not in front.</summary>
        public bool WaitsForGame;
        public string Step = "";
        /// <summary>From 0 to 1.</summary>
        public double Progress;
        public int SecondsLeft;
        public string Game;
        public double Fps;
        public bool Known;
        /// <summary>How far the best FPS may still be, in FPS; null when nothing was tried for this fan speed.</summary>
        public double? Precision;
        public Effect[] Effects = new Effect[0];
        /// <summary>Fan speed and FPS measured, from the quietest.</summary>
        public KeyValuePair<int, double>[] Offers = new KeyValuePair<int, double>[0];
        public HeldPoint Best;
        public AutoSetup Setup;
        public bool EcoRaised;
        public string Message;
    }

    /// <summary>
    /// The "Auto" mode: the user gives a fan speed, the program looks for the most FPS below it, for each game.
    /// Learning goes through the knobs in a scene that does not change, then holds a few settings until the fans are
    /// stable. In use, the settings of the game in front are applied, and lowered a little when a scene is hotter.
    /// The PC always stays in one of its real modes. Use from one thread only.
    /// </summary>
    internal sealed class AutoControl
    {
        private const int MissingReadings = 5, ProcessorTooHot = 95, CardTooHot = 87;
        private const double Resolution = 0.03;

        /// <summary>Between ECO and balanced for the "Power" knob.</summary>
        private static readonly PowerLimit[] Raised =
        {
            PowerLimit.CpuPeak, PowerLimit.CpuBoost, PowerLimit.CpuSustained, PowerLimit.CpuInGame,
            PowerLimit.GpuPower, PowerLimit.GpuOffsetOnMains, PowerLimit.GpuToCpu,
        };

        private readonly string _file, _games;
        private readonly ICpuCap _cap;
        private readonly ICpuClock _clock;
        private readonly IGpuMeter _meter;
        private readonly IGameWatch _watch;
        private readonly Dictionary<PowerLimit, int> _written = new Dictionary<PowerLimit, int>();

        private bool _active, _paused, _ecoRaised, _neverRaise;
        private int _fanLevel = 4;
        private int[] _ladder;
        private AutoSetup _setup;
        private bool _applied;
        private GameProfile _profile;
        private string _message;
        private int _missing;

        // Readings of this second.
        private GameReading _game;
        private int _cpu, _gpu, _fan;
        private int? _watts, _gpuMhz;
        private double? _cpuMhz;

        // Learning
        private IEnumerator<bool> _lesson;
        private string _student, _candidate; // the game being learnt; the one seen until it is certain
        private int _seen;
        private int _untroubled; // seconds without any trouble, until the state is saved as such
        private bool _interrupted;
        private int _planned, _done;
        private string _step = "";

        // In use
        private double _less;
        private int _tooFast, _quiet, _patience = 180; // seconds

        public AutoControl(string folder, ICpuCap cap, ICpuClock clock, IGpuMeter meter, IGameWatch watch)
        {
            _file = Path.Combine(folder, "auto.txt");
            _games = Path.Combine(folder, "Jeux");
            _cap = cap;
            _clock = clock;
            _meter = meter;
            _watch = watch;
            if (!File.Exists(_file)) return;
            foreach (string line in File.ReadAllLines(_file))
            {
                if (line.StartsWith("fan=") && int.TryParse(line.Substring(4), out int level)) _fanLevel = Math.Max(1, Math.Min(FanTable.Levels, level));
                if (line == "state=On") _state = State.On;
                if (line == "state=Trying") _state = State.Trying;
                if (line == "state=Raising")
                {
                    _state = State.Trying;
                    _neverRaise = true; // the PC stopped right then
                }
                if (line == "never-raise") _neverRaise = true;
            }
        }

        public bool Active => _active;
        public int FanLevel => _fanLevel;

        private enum State
        {
            Off,
            /// <summary>New settings are being tried. Found at startup, it means that the PC or the program stopped meanwhile.</summary>
            Trying,
            /// <summary>The same, for the power limits of ECO.</summary>
            Raising,
            On,
        }

        private State _state;

        private void Save(State state)
        {
            _state = state;
            _untroubled = 0;
            var bytes = Encoding.ASCII.GetBytes("fan=" + _fanLevel.ToString(CultureInfo.InvariantCulture) + "\r\nstate=" + state + (_neverRaise ? "\r\nnever-raise" : "") + "\r\n");
            // Through to the disk: it must survive a sudden power off.
            using (var stream = new FileStream(_file, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        /// <summary>At startup: puts back what a crash left behind, and starts again if it was in use.</summary>
        /// <returns>Why it has not started again; null when there is nothing to say.</returns>
        public string Recover(IFirmware firmware)
        {
            if (_state == State.Off) return null;
            _meter.LimitMhz(0);
            _cap.Restore();
            if (firmware.ReadMode() == PowerMode.Eco) RestoreEco(firmware);
            if (_state == State.On)
            {
                Start(firmware, _fanLevel);
                return null;
            }
            Save(State.Off);
            return "Le PC ou le programme s'est arrêté pendant un essai. Le mode Auto n'a pas été réactivé.";
        }

        public void Start(IFirmware firmware, int fanLevel)
        {
            _ladder = firmware.ReadFanLadder();
            if (_ladder == null) throw new InvalidOperationException("Le mode Auto n'est pas disponible sur ce PC.");
            _fanLevel = Math.Max(1, Math.Min(FanTable.Levels, fanLevel));
            Save(State.Trying);
            _less = _tooFast = _quiet = 0;
            if (_active) return; // only another fan speed
            _active = true;
            _paused = _applied = false;
            _missing = 0;
            _message = null;
            _clock.Read(out _, out _); // starts a new measurement
            Apply(firmware, new AutoSetup { Base = PowerMode.Eco });
        }

        public void Learn()
        {
            if (!_active || _lesson != null) return;
            _message = null;
            _less = 0;
            _student = _candidate = null;
            _interrupted = true;
            Save(State.Trying);
            _planned = _done = 0;
            _step = "";
            _lesson = Lesson().GetEnumerator();
        }

        public void StopLearning()
        {
            _lesson = null;
            _tooFast = _quiet = 0;
        }

        public void Stop(IFirmware firmware)
        {
            _active = false;
            StopLearning();
            try { Release(firmware); }
            finally { Save(State.Off); }
        }

        /// <summary>The program closes: puts everything back, and starts again next time.</summary>
        public void Suspend(IFirmware firmware)
        {
            if (!_active) return;
            Stop(firmware);
            Save(State.On);
        }

        private void Release(IFirmware firmware)
        {
            _applied = false;
            _watch.Rest();
            try
            {
                _cap.Restore();
                _meter.LimitMhz(0);
                _meter.Rest();
            }
            finally
            {
                if (_written.Count > 0 && firmware?.ReadMode() == PowerMode.Eco) RestoreEco(firmware);
                _written.Clear();
            }
        }

        private static void RestoreEco(IFirmware firmware)
        {
            foreach (var pair in EcoPower(firmware, 0)) firmware.WritePower(pair.Key, pair.Value);
        }

        /// <param name="raise">0 = ECO, 1 = balanced.</param>
        private static Dictionary<PowerLimit, int> EcoPower(IFirmware firmware, double raise)
        {
            var values = new Dictionary<PowerLimit, int>();
            foreach (var range in firmware.ReadPowerRanges())
                if (Array.IndexOf(Raised, range.Limit) >= 0 && range.Factory.TryGetValue(PowerMode.Eco, out int eco) && range.Factory.TryGetValue(PowerMode.Balanced, out int balanced))
                    values[range.Limit] = range.Snap((int)Math.Round(eco + raise * (balanced - eco)));
            return values;
        }

        private void Apply(IFirmware firmware, AutoSetup setup)
        {
            if (firmware.ReadMode() != setup.Base)
            {
                if (_written.Count > 0 && firmware.ReadMode() == PowerMode.Eco) RestoreEco(firmware);
                _written.Clear();
                firmware.ChangeMode(setup.Base);
            }
            if (setup.Base == PowerMode.Eco && (setup.Power > 0 || _written.Count > 0))
                foreach (var pair in EcoPower(firmware, setup.Power))
                {
                    if (_written.TryGetValue(pair.Key, out int now) && now == pair.Value) continue;
                    firmware.WritePower(pair.Key, pair.Value);
                    _written[pair.Key] = pair.Value;
                }
            if (!_applied || setup.CpuMhz != _setup.CpuMhz) _cap.Set((uint)setup.CpuMhz);
            if (!_applied || setup.GpuMhz != _setup.GpuMhz) CardObeys = _meter.LimitMhz(setup.GpuMhz);
            _setup = setup;
            _applied = true;
        }

        /// <summary>The last limit was accepted by the driver of the graphics card.</summary>
        private bool CardObeys { get; set; }

        private IFirmware _firmware; // during a step only

        /// <summary>To be called every second while Active.</summary>
        /// <returns>Null while it goes on; otherwise why it has just stopped.</returns>
        public string Step(IFirmware firmware, Status status, bool pluggedIn)
        {
            if (!pluggedIn)
            {
                if (!_paused)
                {
                    StopLearning();
                    Release(firmware);
                }
                _paused = true;
                return null;
            }
            if (_paused)
            {
                _paused = false;
                Apply(firmware, new AutoSetup { Base = PowerMode.Eco });
                return null;
            }
            if (status.Mode != _setup.Base)
            {
                Stop(firmware);
                return "Le mode a été changé avec Fn+Q ou Lenovo Vantage.";
            }
            _clock.Read(out _cpuMhz, out _);
            status.Mhz = _cpuMhz;
            if (!status.Cpu.HasValue || !status.Fan.HasValue)
            {
                if (++_missing < MissingReadings) return null;
                Stop(firmware);
                return status.Cpu.HasValue ? "Le PC ne donne plus la vitesse du ventilateur." : "Le PC ne donne plus la température du processeur.";
            }
            _missing = 0;
            _cpu = status.Cpu.Value;
            _gpu = status.Gpu ?? 0;
            _fan = status.Fan.Value;
            _game = _watch.Read();
            bool playing = _game.Name != null && _game.Fps >= 5;
            _watts = _gpuMhz = null;
            if (playing || _gpu >= 50) // measuring keeps the card awake
            {
                _watts = status.GpuWatts = _meter.ReadWatts();
                _gpuMhz = _meter.ReadMhz();
            }
            else _meter.Rest();

            _firmware = firmware;
            try
            {
                if (_lesson != null) StepLesson(playing);
                else
                {
                    Use(playing);
                    if (_state != State.On && ++_untroubled >= 60) Save(State.On);
                }
            }
            finally { _firmware = null; }
            return null;
        }

        /// <summary>Applies what is known about the game in front.</summary>
        private void Use(bool playing)
        {
            if (playing && _profile?.Game != _game.Name)
            {
                var known = GameProfile.Load(_games, _game.Name);
                if (known != null || _profile == null || !_watch.IsOpen(_profile.Game))
                {
                    _profile = known;
                    _less = _tooFast = _quiet = 0;
                    _patience = 180;
                }
            }
            else if (_profile != null && !playing && !_watch.IsOpen(_profile.Game)) _profile = null;

            var best = _profile?.Best(TooFast);
            if (best == null)
            {
                // Nothing known, or nothing quiet enough: the coolest settings.
                Apply(_firmware, new AutoSetup { Base = PowerMode.Eco });
                return;
            }
            if (playing && !best.IsFactoryEco)
            {
                bool loud = _fan > TooFast || _cpu >= ProcessorTooHot || _gpu > CardTooHot;
                _tooFast = loud ? _tooFast + 1 : 0;
                _quiet = loud ? 0 : _quiet + 1;
                if (_tooFast >= 40)
                {
                    _less = Math.Min(best.Aim, _less + 0.04);
                    _tooFast = 0;
                    _patience = Math.Min(2 * _patience, 3600); // it was tried too early
                }
                else if (_quiet >= _patience && _less > 0)
                {
                    _less = Math.Max(0, _less - 0.04);
                    _quiet = 0;
                }
            }
            Apply(_firmware, _profile.SetupFor(best.IsFactoryEco ? best.Aim : Math.Max(0, best.Aim - _less)));
        }

        /// <summary>Clearly faster than the speed asked for: 40 % of the way to the next one.</summary>
        private double TooFast => FanLimit(_fanLevel);

        private double FanLimit(int level) => level < _ladder.Length ? _ladder[level - 1] + 0.4 * (_ladder[level] - _ladder[level - 1]) : double.MaxValue;

        private void StepLesson(bool playing)
        {
            if (playing && _student == null)
            {
                // Not a program only passed through on the way back to the game.
                _seen = _candidate == _game.Name ? _seen + 1 : 1;
                _candidate = _game.Name;
                if (_seen < 5) return;
                _student = _game.Name;
                _profile = GameProfile.Load(_games, _student) ?? new GameProfile(_student);
            }
            if (!playing || _game.Name != _student)
            {
                _interrupted = true;
                if (_student == null || _watch.IsOpen(_student)) return;
                _message = "Le jeu s'est fermé avant la fin. Relance-le et clique sur Optimiser.";
                StopLearning();
                return;
            }
            _done++;
            if (!_lesson.MoveNext()) StopLearning();
        }

        private sealed class Measure
        {
            public double Fps, Watts, GpuMhz, CpuMhz;
        }

        /// <summary>One value per second; starts again when the game was left meanwhile.</summary>
        private IEnumerable<bool> Take(int settle, int seconds, Measure result)
        {
            _interrupted = false;
            double fps = 0, watts = 0, gpu = 0, cpu = 0;
            for (int second = 1; second <= settle + seconds; second++)
            {
                yield return true;
                if (_interrupted)
                {
                    _interrupted = false;
                    second = fps > 0 ? Math.Min(second, settle) - 5 : 0;
                    second = Math.Max(0, second);
                    fps = watts = gpu = cpu = 0;
                    continue;
                }
                if (second <= settle) continue;
                fps += _game.Fps / seconds;
                watts += (_watts ?? 0) / (double)seconds;
                gpu += (_gpuMhz ?? 0) / (double)seconds;
                cpu += (_cpuMhz ?? 0) / seconds;
            }
            result.Fps = fps;
            result.Watts = watts;
            result.GpuMhz = gpu;
            result.CpuMhz = cpu;
        }

        private const int Settle = 6, Count = 10, HoldMost = 120, HoldLeast = 50;
        private static readonly double[] Positions = { 0, 0.35, 0.7 };

        private const int Curves = 72 + 16 + 3 * 4 * (Settle + Count), Held = 80; // seconds

        private IEnumerable<bool> Lesson()
        {
            var profile = _profile;
            if (profile.HasCurves)
            {
                _planned = 26 + 3 * Held;
                _step = "Vérification de ce qui est déjà connu";
                Apply(_firmware, profile.SetupForAll());
                var now = new Measure();
                foreach (bool _ in Take(16, Count, now)) yield return true;
                // Another scene, another graphics quality, or everything already tried: from the beginning.
                if (Math.Abs(now.Fps / profile.TopFps - 1) > 0.08 || double.IsNaN(NextAim(profile))) _profile = profile = new GameProfile(profile.Game);
            }
            if (!profile.HasCurves)
            {
                _planned = _done + Curves + 5 * Held;
                foreach (bool _ in FindBase(profile)) yield return true;
                foreach (bool _ in FindCurves(profile)) yield return true;
                profile.Save(_games);
            }

            if (!profile.Points.Any(p => p.IsFactoryEco))
            {
                _step = "Essai du mode ECO normal";
                foreach (bool _ in Hold(profile, -1)) yield return true;
            }

            // Which share of the highest FPS can the fans bear? The highest, the lowest, then halfway each time.
            for (int trial = 1; trial <= 7; trial++)
            {
                double aim = NextAim(profile);
                if (double.IsNaN(aim)) break;
                _step = "Essai stable " + trial + " : " + Math.Round(aim * profile.TopFps) + " FPS visés";
                _planned = Math.Max(_planned, _done + HoldLeast);
                foreach (bool _ in Hold(profile, aim)) yield return true;
            }
            var best = profile.Best(TooFast);
            if (best != null && profile.LowestAim > 0.97) _message = "Aucun réglage ne change les FPS : une limite de FPS ou V-Sync est sans doute active dans le jeu.";
            else if (best == null) _message = "Aucun réglage ne tient ce ventilateur dans ce jeu. Monte le ventilateur ou baisse la qualité graphique.";
            Finished = best == null ? _message : "Terminé : " + Math.Round(best.Fps) + " FPS à " + best.Fan.ToString("N0", SwitchForm.French) + " tr/min dans " + profile.Game + ".";
        }

        /// <summary>The result of the learning that has just ended; to be cleared by the reader.</summary>
        public string Finished { get; set; }

        /// <returns>NaN when nothing more is worth a trial.</returns>
        private double NextAim(GameProfile profile)
        {
            profile.Bracket(TooFast, out double good, out double bad);
            if (good < 0 && bad > 1) return 1;
            if (good < 0) return bad - profile.LowestAim < Resolution ? double.NaN : profile.LowestAim;
            if (bad > 1) return good >= 1 - Resolution ? double.NaN : 1;
            return bad - good < Resolution ? double.NaN : (good + bad) / 2;
        }

        /// <summary>ECO with more power is the quietest, if the PC accepts it. Otherwise balanced, slowed down.</summary>
        private IEnumerable<bool> FindBase(GameProfile profile)
        {
            Measure eco = new Measure(), raised = new Measure(), balanced = new Measure();
            _ecoRaised = false;
            _step = "Mode ECO";
            Apply(_firmware, new AutoSetup { Base = PowerMode.Eco });
            foreach (bool _ in Take(16, Count, eco)) yield return true;
            if (!_neverRaise)
            {
                _step = "Mode ECO avec plus de puissance";
                Save(State.Raising);
                Apply(_firmware, new AutoSetup { Base = PowerMode.Eco, Power = 1 });
                foreach (bool _ in Take(10, Count, raised)) yield return true;
            }
            _step = "Mode Équilibré";
            Apply(_firmware, new AutoSetup { Base = PowerMode.Balanced });
            foreach (bool _ in Take(16, Count, balanced)) yield return true;
            Save(State.Trying);
            // "Raised" means that the PC really uses more power, not only that it has kept the value.
            _ecoRaised = raised.Fps > 1.04 * eco.Fps || raised.Watts > 1.08 * eco.Watts;
            profile.Base = (_ecoRaised ? raised.Fps : eco.Fps) >= 0.95 * balanced.Fps ? PowerMode.Eco : PowerMode.Balanced;
        }

        private IEnumerable<bool> FindCurves(GameProfile profile)
        {
            var knobs = new List<Knob>();
            if (profile.Base == PowerMode.Eco && _ecoRaised) knobs.Add(Knob.Power);
            knobs.Add(Knob.GpuClock);
            knobs.Add(Knob.CpuClock);
            double full = profile.Base == PowerMode.Eco && !_ecoRaised ? 0 : 1; // power that does nothing stays at its lowest

            var before = new Measure();
            _step = "Mesure de référence";
            Apply(_firmware, profile.Setup(k => k == Knob.Power ? full : 1));
            foreach (bool _ in Take(12, Count, before)) yield return true;
            profile.GpuTop = (int)before.GpuMhz;
            profile.CpuTop = (int)before.CpuMhz;
            double top = before.Fps;
            var curves = new Dictionary<Knob, GameProfile.Curve>();
            foreach (var knob in knobs)
            {
                if (knob == Knob.GpuClock && profile.GpuTop == 0 || knob == Knob.CpuClock && profile.CpuTop == 0) continue;
                var fps = new double[Positions.Length];
                bool obeys = true;
                for (int i = 0; i < Positions.Length; i++)
                {
                    _step = "Effet de : " + AutoPanel.NameOf(knob).ToLowerInvariant() + ", " + (i + 1) + " sur " + Positions.Length;
                    var setup = profile.Setup(k => k == knob ? Positions[i] : k == Knob.Power ? full : 1);
                    Apply(_firmware, setup);
                    if (knob == Knob.GpuClock && !CardObeys) obeys = false;
                    if (!obeys) break;
                    var result = new Measure();
                    foreach (bool _ in Take(Settle, Count, result)) yield return true;
                    if (knob == Knob.GpuClock && result.GpuMhz > 1.1 * setup.GpuMhz) obeys = false;
                    fps[i] = result.Fps;
                }
                // The scene may have changed a little meanwhile: compared with the mean of before and after.
                _step = "Mesure de référence";
                Apply(_firmware, profile.Setup(k => k == Knob.Power ? full : 1));
                if (!obeys)
                {
                    _message = "Le pilote NVIDIA refuse la limite de fréquence de la carte graphique : elle n'est pas utilisée.";
                    continue;
                }
                var after = new Measure();
                foreach (bool _ in Take(Settle, Count, after)) yield return true;
                double reference = (before.Fps + after.Fps) / 2;
                before = after;
                var curve = new GameProfile.Curve();
                for (int i = 0; i < Positions.Length; i++) curve.Points.Add(new KeyValuePair<double, double>(Positions[i], Math.Min(1, fps[i] / reference)));
                curve.Points.Add(new KeyValuePair<double, double>(1, 1));
                curve.Correlation = Correlation(curve.Points);
                curves[knob] = curve;
            }
            foreach (var pair in curves) profile.Curves[pair.Key] = pair.Value;
            profile.TopFps = top;
        }

        /// <summary>Pearson's coefficient. 0 when the FPS hardly change: noise would give any value.</summary>
        internal static double Correlation(IList<KeyValuePair<double, double>> points)
        {
            if (points.Max(p => p.Value) - points.Min(p => p.Value) < 0.02) return 0;
            double x = points.Average(p => p.Key), y = points.Average(p => p.Value);
            return points.Sum(p => (p.Key - x) * (p.Value - y)) / Math.Sqrt(points.Sum(p => (p.Key - x) * (p.Key - x)) * points.Sum(p => (p.Value - y) * (p.Value - y)));
        }

        /// <summary>Keeps the settings until the temperatures and the fans are stable.</summary>
        private IEnumerable<bool> Hold(GameProfile profile, double aim)
        {
            Apply(_firmware, profile.SetupFor(aim));
            _interrupted = false;
            var last = new Queue<double[]>(); // heat, fan, FPS
            const int Window = 24;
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
                last.Enqueue(new[] { (_cpu + _gpu) / 2.0, _fan, _game.Fps });
                if (last.Count > Window) last.Dequeue();
                if (last.Count < Window) continue;
                double heat = Trend(last, 0), fan = Trend(last, 1);
                bool rising = heat > 0.7 || fan > 60, falling = heat < -0.7 || fan < -60;
                if (_cpu >= ProcessorTooHot + 3 || _gpu > CardTooHot + 2) break; // no need to insist
                if (second >= HoldLeast && !rising && !falling) break;
            }
            profile.Points.RemoveAll(p => Math.Abs(p.Aim - aim) < 0.001);
            profile.Points.Add(new HeldPoint
            {
                Aim = aim, Fan = (int)Math.Round(last.Skip(last.Count / 2).Average(l => l[1])), Fps = last.Average(l => l[2]),
                TooHot = _cpu >= ProcessorTooHot || _gpu > CardTooHot,
            });
            profile.Save(_games);
        }

        /// <summary>Second half compared with the first one.</summary>
        private static double Trend(Queue<double[]> values, int column) =>
            values.Skip(values.Count / 2).Average(v => v[column]) - values.Take(values.Count / 2).Average(v => v[column]);

        public AutoStatus Describe()
        {
            if (!_active) return null;
            var status = new AutoStatus
            {
                Paused = _paused, Learning = _lesson != null, WaitsForGame = _lesson != null && _interrupted, Step = _step,
                Game = _profile?.Game ?? _game.Name, Fps = _game.Fps, Setup = _setup, Message = _message,
                EcoRaised = _setup.Base == PowerMode.Eco && _setup.Power > 0,
            };
            if (_lesson != null)
            {
                status.Progress = _planned == 0 ? 0 : Math.Min(0.99, _done / (double)Math.Max(_planned, _done + 10));
                status.SecondsLeft = _planned == 0 ? 0 : Math.Max(10, _planned - _done);
            }
            if (_profile == null || !_profile.HasCurves) return status;
            status.Known = true;
            status.Effects = _profile.Curves.Select(c => new AutoStatus.Effect
            {
                Knob = c.Key, Correlation = c.Value.Correlation, Fps = Math.Max(0, 1 - c.Value.Points.Min(p => p.Value)) * _profile.TopFps,
            }).ToArray();
            status.Best = _profile.Best(TooFast);
            _profile.Bracket(TooFast, out double good, out double bad);
            if (good >= 0) status.Precision = Math.Max(0.01, (bad > 1 ? 1 - good : bad - good) / 2) * _profile.TopFps;
            var offers = new List<KeyValuePair<int, double>>();
            for (int level = 1; level <= _ladder.Length; level++)
            {
                var best = _profile.Best(FanLimit(level));
                if (best != null && (offers.Count == 0 || best.Fps > 1.01 * offers[offers.Count - 1].Value)) offers.Add(new KeyValuePair<int, double>(_ladder[level - 1], best.Fps));
            }
            status.Offers = offers.ToArray();
            return status;
        }
    }
}
