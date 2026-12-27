using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LenovoPowerSwitch
{
    internal enum EcoTestPart
    {
        None,
        /// <summary>Power and other limits, in a heavy scene.</summary>
        Power,
        /// <summary>The 60 FPS limit of ECO, in a light scene.</summary>
        FpsLimit,
    }

    /// <summary>What "ECO Test" does right now, for the window.</summary>
    internal sealed class EcoTestStatus
    {
        /// <summary>None when nothing runs.</summary>
        public EcoTestPart Running;
        public bool WaitsForGame;
        public string Step = "";
        /// <summary>From 0 to 1.</summary>
        public double Progress;
        public int SecondsLeft;
        public string Game;
        public double Fps;
        /// <summary>The text to copy, with the parts done; null before the first test.</summary>
        public string Report;
    }

    /// <summary>
    /// "ECO Test": can other settings change while the PC keeps the fan curve of ECO? With a game on a still scene, it tries
    /// each setting, measures what the PC really does (watts, frequencies, FPS), and compares its fans with the other modes.
    /// It never sends a fan table other than the factory one, and ends in ECO with the factory values. Use from one thread only.
    /// </summary>
    internal sealed class EcoTest
    {
        /// <summary>The limits set to the values of balanced.</summary>
        private static readonly PowerLimit[] Tried =
        {
            PowerLimit.CpuPeak, PowerLimit.CpuBoost, PowerLimit.CpuSustained, PowerLimit.CpuInGame,
            PowerLimit.GpuPower, PowerLimit.GpuOffsetOnMains, PowerLimit.GpuToCpu,
        };

        private sealed class Sample
        {
            public int Cpu, Gpu, Fan;
            public int? Watts, GpuMhz;
            public double? CpuMhz;
            public double Fps;
        }

        /// <summary>One set of values, held for a while. The means are the ones of its end.</summary>
        private sealed class Stage
        {
            public string Name;
            public double Cpu, Gpu, Fan, Watts, GpuMhz, CpuMhz, Fps, Spread;
            /// <summary>Held at 60 by something: the PC could do more.</summary>
            public bool AtSixty => Fps >= 57 && Fps <= 62 && Spread < 2.5;
            public string Course = "";
        }

        private readonly string _folder;
        private readonly ICpuCap _cap;
        private readonly ICpuClock _clock;
        private readonly IGpuMeter _meter;
        private readonly IGameWatch _watch;
        private readonly ISurroundings _around;
        private readonly Dictionary<EcoTestPart, string> _reports = new Dictionary<EcoTestPart, string>();
        private EcoTestPart _part;

        private bool _active, _crashed;
        private PowerMode _expected; // the mode this test has set
        private IEnumerator<bool> _run;
        private IFirmware _firmware;
        private string _step = "";
        private int _done, _planned, _hot;

        private string _game, _candidate, _gameError;
        private int _seen;
        private GameReading _reading;
        private bool _interrupted;
        private Sample _now;

        private readonly List<Stage> _stages = new List<Stage>();
        private readonly List<string> _notes = new List<string>(), _verdict = new List<string>();
        private readonly HashSet<PowerMode> _forms = new HashSet<PowerMode>(); // identifiers used since the values of ECO were put back
        private IReadOnlyList<FanCurve> _curves = new FanCurve[0];
        private string _pc = "";

        public EcoTest(string folder, ICpuCap cap, ICpuClock clock, IGpuMeter meter, IGameWatch watch, ISurroundings around)
        {
            _folder = folder;
            _cap = cap;
            _clock = clock;
            _meter = meter;
            _watch = watch;
            _around = around;
            foreach (var part in new[] { EcoTestPart.Power, EcoTestPart.FpsLimit })
            {
                if (!File.Exists(FileOf(part))) continue;
                string text = File.ReadAllText(FileOf(part));
                int end = text.IndexOf('\n');
                if (end < 0) continue;
                _reports[part] = text.Substring(end + 1);
                if (!text.StartsWith("Testing")) continue;
                _crashed = true;
                _part = part;
            }
        }

        private string FileOf(EcoTestPart part) => Path.Combine(_folder, "eco-test-" + part + ".txt");

        public bool Active => _active;

        /// <summary>The answer of the test that has just ended; to be cleared by the reader.</summary>
        public string Finished { get; set; }

        /// <summary>At startup: puts back what a test cut short has left.</summary>
        /// <returns>What happened; null for nothing.</returns>
        public string Recover(IFirmware firmware)
        {
            if (!_crashed) return null;
            _crashed = false;
            _forms.Add(PowerMode.Unknown);
            _forms.Add(PowerMode.Eco);
            _firmware = firmware;
            _expected = firmware.ReadMode();
            _around.ResumeLenovo(afterCrash: true);
            try { PutBack(); }
            finally { _firmware = null; }
            Save(false, "Le PC ou le programme s'est arrêté pendant l'étape décrite ici.\r\n" + _reports[_part]);
            return "Le PC ou le programme s'est arrêté pendant le test. Le résultat partiel est dans la fenêtre « ECO Test ».";
        }

        public void Start(IFirmware firmware)
        {
            if (_active) return;
            if (firmware.ReadFanLadder() == null) throw new InvalidOperationException("Ce test n'est pas disponible sur ce PC.");
            firmware.ChangeMode(_expected = PowerMode.Eco);
            _active = true;
        }

        public void Run(IFirmware firmware, EcoTestPart part)
        {
            if (!_active || _run != null) return;
            _part = part;
            _stages.Clear();
            _notes.Clear();
            _verdict.Clear();
            _game = _candidate = _gameError = null;
            _done = _hot = 0;
            _planned = part == EcoTestPart.Power ? 1500 : 260;
            _step = "";
            _interrupted = true;
            _curves = firmware.ReadFanCurves();
            _pc = firmware.Describe();
            _clock.Read(out _, out _); // starts a new measurement
            _run = (part == EcoTestPart.Power ? TestPower() : TestFpsLimit()).GetEnumerator();
        }

        /// <summary>Ends the measurements; the PC stays in ECO.</summary>
        public void Interrupt(IFirmware firmware, string reason, bool keepMode = false)
        {
            if (_run == null) return;
            _run = null;
            _firmware = firmware;
            _verdict.Insert(0, "TEST INTERROMPU pendant « " + _step + " » : " + reason + ".");
            try { PutBack(keepMode); }
            finally
            {
                _firmware = null;
                Save(false, Compose());
            }
        }

        public void Stop(IFirmware firmware)
        {
            _active = false;
            Interrupt(firmware, "ECO Test quitté");
            _watch.Rest();
            _meter.Rest();
        }

        /// <summary>To be called every second while Active.</summary>
        /// <returns>Null while it goes on; otherwise why it has just stopped.</returns>
        public string Step(IFirmware firmware, Status status, bool pluggedIn)
        {
            if (status.Mode != _expected)
            {
                bool running = _run != null;
                Interrupt(firmware, "mode changé avec Fn+Q ou Lenovo Vantage", keepMode: true);
                Stop(firmware);
                return running ? "Le mode a changé pendant le test (Fn+Q ou Lenovo Vantage)." : "Le mode a été changé avec Fn+Q ou Lenovo Vantage.";
            }
            if (_run == null)
            {
                _watch.Rest();
                _meter.Rest();
                return null;
            }
            if (!pluggedIn)
            {
                Interrupt(firmware, "PC sur batterie");
                return null;
            }

            _clock.Read(out double? cpuMhz, out _);
            try { _reading = _watch.Read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _reading = default;
                _gameError = ex.Message;
            }
            _now = new Sample
            {
                Cpu = status.Cpu ?? 0, Gpu = status.Gpu ?? 0, Fan = status.Fan ?? 0, CpuMhz = cpuMhz,
                Watts = status.GpuWatts = _meter.ReadWatts(), GpuMhz = _meter.ReadMhz(), Fps = _reading.Fps,
            };
            _hot = _now.Gpu > 90 || _now.Cpu >= 101 ? _hot + 1 : 0;
            if (_hot >= 20)
            {
                Interrupt(firmware, "trop chaud, processeur " + _now.Cpu + " °C, carte graphique " + _now.Gpu + " °C");
                return null;
            }

            // Without FPS (the reading failed, or the game is not seen), a busy card in the background of nothing else will do.
            bool playing = _reading.Name != null && (_reading.Fps >= 5 || _now.Watts >= 35) || _gameError != null && _now.Watts >= 35;
            string name = _reading.Name ?? "jeu inconnu";
            if (playing && _game == null)
            {
                // Not a program only passed through on the way back to the game.
                _seen = _candidate == name ? _seen + 1 : 1;
                _candidate = name;
                if (_seen < 5) return null;
                _game = name;
            }
            if (!playing || name != _game)
            {
                _interrupted = true;
                if (_game != null && _gameError == null && !_watch.IsOpen(_game)) Interrupt(firmware, "le jeu s'est fermé");
                return null;
            }
            _done++;
            _firmware = firmware;
            try
            {
                if (_run.MoveNext()) return null;
                _run = null;
                Finished = _verdict[0];
                PutBack();
                Save(false, Compose());
            }
            finally { _firmware = null; }
            return null;
        }

        private IEnumerable<bool> TestPower()
        {
            var power = _firmware.ReadPowerRanges()
                .Where(r => Array.IndexOf(Tried, r.Limit) >= 0 && r.Factory.ContainsKey(PowerMode.Eco) && r.Factory.ContainsKey(PowerMode.Balanced))
                .OrderBy(r => Array.IndexOf(Tried, r.Limit)).ToArray();
            _notes.Add("Valeurs d'usine ECO -> Équilibré : " + string.Join(", ", power.Select(r => r.Limit + " " + r.Factory[PowerMode.Eco] + " -> " + r.Factory[PowerMode.Balanced])));
            _notes.Add("Relu en ECO avant toute écriture : " + ReadAll(power, PowerMode.Unknown) + " ; avec le mode dans l'identifiant : " + ReadAll(power, PowerMode.Eco));

            var eco = Begin("ECO normal");
            foreach (bool _ in Hold(eco, 60, 240)) yield return true;
            if (eco.AtSixty)
            {
                _verdict.Add("PAS DE RÉPONSE sur les puissances : les FPS sont collés à 60 en ECO (" + Round(eco.Fps) + " FPS), un limiteur est actif. Il faut une scène plus lourde, sous 55 FPS.");
                yield break;
            }

            // Two ways to name a limit: without the mode, as in custom mode, or with it, as in the tables of the PC.
            Stage raised = null;
            var form = PowerMode.Unknown;
            foreach (var candidate in new[] { PowerMode.Unknown, PowerMode.Eco })
            {
                string how = candidate == PowerMode.Unknown ? "identifiant sans mode" : "identifiant avec mode";
                var stage = Begin("ECO + puissances d'Équilibré (" + how + ")");
                _notes.Add("Écrit, " + how + " : " + WriteAll(power, candidate, r => PowerMode.Balanced));
                foreach (bool _ in Take(stage, 12, 25)) yield return true;
                _notes.Add("Relu, " + how + " : " + ReadAll(power, candidate));
                form = candidate;
                if (Differs(eco, stage))
                {
                    raised = stage;
                    break;
                }
                WriteAll(power, candidate, r => PowerMode.Eco);
            }

            var effective = new List<string>();
            if (raised != null)
            {
                raised = Begin("ECO + puissances d'Équilibré, ventilateur stabilisé");
                foreach (bool _ in Hold(raised, 60, 300)) yield return true;
                foreach (var one in power.Where(r => r.Factory[PowerMode.Eco] != r.Factory[PowerMode.Balanced]))
                {
                    var stage = Begin("ECO + seulement " + one.Limit + " = " + one.Factory[PowerMode.Balanced]);
                    WriteAll(power, form, r => r == one ? PowerMode.Balanced : PowerMode.Eco);
                    foreach (bool _ in Take(stage, 10, 15)) yield return true;
                    if (Differs(eco, stage)) effective.Add(one.Limit + " (" + Signed(stage.Watts - eco.Watts) + " W, " + Signed(stage.Fps - eco.Fps) + " FPS)");
                }
                WriteAll(power, form, r => PowerMode.Eco);
            }
            var again = Begin("ECO normal, de nouveau");
            foreach (bool _ in Take(again, 25, 20)) yield return true;

            string card = "non essayée, fréquence non lue", processor = card;
            if (again.GpuMhz > 0)
            {
                int limit = Math.Max(300, (int)(0.75 * again.GpuMhz / 15) * 15);
                var stage = Begin("ECO + carte graphique limitée à " + limit + " MHz (pilote NVIDIA)");
                bool accepted = _meter.LimitMhz(limit);
                if (accepted) foreach (bool _ in Take(stage, 8, 15)) yield return true;
                else _stages.Remove(stage);
                _meter.LimitMhz(0);
                card = !accepted ? "NON, le pilote la refuse"
                    : (stage.GpuMhz <= limit + 50 ? "OUI, " : "NON, ") + limit + " MHz demandés, " + Round(stage.GpuMhz) + " mesurés";
            }
            if (again.CpuMhz > 0)
            {
                int limit = (int)(0.7 * again.CpuMhz / 100) * 100;
                var stage = Begin("ECO + processeur limité à " + limit + " MHz (Windows)");
                _cap.Set((uint)limit);
                foreach (bool _ in Take(stage, 8, 15)) yield return true;
                _cap.Restore();
                processor = (stage.CpuMhz <= 1.08 * limit ? "OUI, " : "NON, ") + limit + " MHz demandés, " + Round(stage.CpuMhz) + " mesurés";
            }

            var balanced = Begin("Équilibré normal");
            _firmware.ChangeMode(_expected = PowerMode.Balanced);
            _forms.Clear(); // the firmware has loaded its own values
            if (form == PowerMode.Eco) _forms.Add(form);
            foreach (bool _ in Hold(balanced, 60, 240)) yield return true;

            // The mode of "Perso", with the values of ECO and the factory fan table: same heat as in ECO, other fan curve.
            var custom = BeginCustom();
            foreach (bool _ in Hold(custom, 60, 240)) yield return true;

            Conclude(eco, raised, balanced, custom, form, effective, card, processor);
        }

        private Stage BeginCustom()
        {
            var stage = Begin("Mode personnalisé avec les puissances d'ECO");
            _firmware.ChangeMode(_expected = PowerMode.Custom);
            _notes.Add("Table du ventilateur en entrant en mode personnalisé : " + _firmware.ReadFanTable());
            _firmware.WriteFanTable(FanTable.For(1));
            foreach (var limit in PowerPlan.For(new Target { Mode = PowerMode.Eco }, _firmware.ReadPowerRanges())) _firmware.WritePower(limit.Key, limit.Value);
            _notes.Add("Table du ventilateur après écriture de 1 à 10 : " + _firmware.ReadFanTable());
            return stage;
        }

        /// <summary>Where does the 60 FPS limit of ECO come from, and does ECO stay without it?</summary>
        private IEnumerable<bool> TestFpsLimit()
        {
            var eco = Begin("ECO normal");
            foreach (bool _ in Take(eco, 15, 20)) yield return true;
            if (eco.Fps < 57)
            {
                _verdict.Add("PAS DE RÉPONSE sur le limiteur : seulement " + Round(eco.Fps) + " FPS en ECO. Il faut baisser la qualité graphique pour dépasser largement 60.");
                yield break;
            }
            int ecoHz = _around.ReadHz();
            var inEco = _around.Snapshot();
            foreach (bool _ in Take(new Stage(), 0, 5)) yield return true;
            var inEcoLater = _around.Snapshot();

            var balanced = Begin("Équilibré normal");
            _firmware.ChangeMode(_expected = PowerMode.Balanced);
            foreach (bool _ in Take(balanced, 15, 20)) yield return true;
            int hz = _around.ReadHz();
            _notes.Add("Écran : " + ecoHz + " Hz en ECO, " + hz + " Hz en Équilibré.");
            _notes.Add("Ce qui change entre ECO et Équilibré (pilote NVIDIA, Windows, Lenovo) : " + Differences(inEco, inEcoLater, _around.Snapshot()));
            if (eco.AtSixty && balanced.AtSixty || balanced.Fps < 1.05 * eco.Fps)
            {
                _verdict.Add("Limiteur propre à ECO : NON VU, " + Round(eco.Fps) + " FPS en ECO et " + Round(balanced.Fps) + " en Équilibré. Une limite du jeu, V-Sync ou la puissance peut l'expliquer.");
                yield break;
            }
            if (!eco.AtSixty)
            {
                _verdict.Add("Limiteur à 60 FPS en ECO : NON, le jeu fait " + Round(eco.Fps) + " FPS en ECO et " + Round(balanced.Fps) + " en Équilibré.");
                yield break;
            }

            var custom = BeginCustom();
            foreach (bool _ in Take(custom, 15, 20)) yield return true;

            string kept = null;
            _notes.Add("Programmes Lenovo ouverts : " + string.Join(", ", _around.LenovoPrograms()));
            var without = Begin("ECO choisi pendant que les services Lenovo sont arrêtés");
            _firmware.ChangeMode(_expected = PowerMode.Balanced);
            var stopped = _around.PauseLenovo();
            if (stopped.Length == 0) _notes.Add("Services Lenovo absents, déjà arrêtés ou protégés : essai non fait.");
            else
            {
                foreach (bool _ in Take(new Stage(), 0, 5)) yield return true;
                _notes.Add("Services arrêtés pour l'essai : " + string.Join(", ", stopped) + ". Programmes Lenovo restants : " + string.Join(", ", _around.LenovoPrograms()));
                _firmware.ChangeMode(_expected = PowerMode.Eco);
                foreach (bool _ in Take(without, 15, 20)) yield return true;
                if (without.Fps > 63) kept = "OUI, si ECO est choisi sans les services Lenovo : " + Round(without.Fps) + " FPS, ventilateur " + Round(without.Fan) + " tr/min (" + Round(eco.Fan) + " avec le limiteur)";
                _around.ResumeLenovo(afterCrash: false);
                if (kept != null)
                {
                    var back = Begin("ECO, services Lenovo relancés");
                    foreach (bool _ in Take(back, 15, 20)) yield return true;
                    kept += ". Une fois les services relancés, " + (back.AtSixty ? "le limiteur revient" : "le jeu reste à " + Round(back.Fps) + " FPS");
                }
            }

            _verdict.Add("Limiteur à 60 FPS en ECO : OUI, " + Round(eco.Fps) + " FPS en ECO, " + Round(balanced.Fps) + " en Équilibré, " + Round(custom.Fps) + " en mode personnalisé avec les puissances d'ECO.");
            _verdict.Add("Garder ECO sans ce limiteur : " + (kept ?? (stopped.Length == 0 ? "PAS DE RÉPONSE, aucun service Lenovo n'a pu être arrêté"
                : "NON en arrêtant les services Lenovo, le limiteur vient donc sans doute du firmware ou du pilote. La liste de ce qui change entre ECO et Équilibré aide à le savoir")) + ".");
        }

        /// <summary>What differs in the other mode, without what changes all the time.</summary>
        private static string Differences(Dictionary<string, string> first, Dictionary<string, string> second, Dictionary<string, string> other)
        {
            string Of(Dictionary<string, string> values, string key) => values.TryGetValue(key, out string value) ? value : "absent";
            string Short(string value) => value.Length > 60 ? value.Substring(0, 60) + "…" : value;
            var changed = first.Keys.Union(second.Keys).Union(other.Keys).OrderBy(k => k)
                .Where(k => Of(first, k) == Of(second, k) && Of(second, k) != Of(other, k)).ToArray();
            return changed.Length == 0 ? "rien" : string.Join(" | ", changed.Take(60).Select(k => k + " : " + Short(Of(second, k)) + " -> " + Short(Of(other, k))))
                + (changed.Length > 60 ? " | et " + (changed.Length - 60) + " autres" : "");
        }

        private void Conclude(Stage eco, Stage raised, Stage balanced, Stage custom, PowerMode form, List<string> effective, string card, string processor)
        {
            if (raised != null)
            {
                _verdict.Add("Augmenter les puissances en restant en ECO : OUI, " + Round(eco.Watts) + " -> " + Round(raised.Watts) + " W, "
                    + Round(eco.Fps) + " -> " + Round(raised.Fps) + " FPS (identifiant " + (form == PowerMode.Eco ? "avec" : "sans") + " mode)."
                    + " Réglages qui agissent seuls : " + (effective.Count == 0 ? "aucun" : string.Join(", ", effective)) + ".");
                int own = Expected(PowerMode.Eco, raised), loud = Expected(PowerMode.Custom, raised);
                string fan = Round(raised.Fan) + " tr/min mesurés ; à ces températures, la courbe publiée donne " + Rpm(own) + " en ECO et " + Rpm(loud) + " en mode personnalisé.";
                _verdict.Add("Garder alors le ventilateur d'ECO : " + (loud == 0 ? "PAS DE RÉPONSE, courbe non publiée. "
                    : raised.Fan <= loud - 250 ? "OUI, " : own > 0 && Math.Abs(own - loud) < 250 ? "PAS DE RÉPONSE, les deux courbes se confondent ici. " : "NON, ") + fan);
            }
            else if (_stages.Any(s => s.AtSixty && s.Name.StartsWith("ECO +")))
                _verdict.Add("Augmenter les puissances en restant en ECO : PAS DE RÉPONSE, les FPS ont touché le limiteur à 60. Il faut une scène plus lourde.");
            else if (!Differs(eco, balanced) || eco.Fps > 0 && balanced.Fps < 1.03 * eco.Fps)
                _verdict.Add("Augmenter les puissances en restant en ECO : PAS DE RÉPONSE, même Équilibré ne donne pas plus dans cette scène ("
                    + Round(eco.Fps) + " et " + Round(balanced.Fps) + " FPS, " + Round(eco.Watts) + " et " + Round(balanced.Watts) + " W). Il faut une scène plus lourde, sans V-Sync ni limite de FPS.");
            else
                _verdict.Add("Augmenter les puissances en restant en ECO : NON, aucun effet avec les deux identifiants (" + Round(eco.Watts) + " W, contre " + Round(balanced.Watts) + " W en Équilibré).");
            _verdict.Add("Limiter la carte graphique en ECO : " + card + ".");
            _verdict.Add("Limiter le processeur en ECO : " + processor + ".");
            _verdict.Add("Même puissance, ECO puis mode personnalisé : " + Round(eco.Fan) + " tr/min (" + Round(eco.Cpu) + "/" + Round(eco.Gpu) + " °C) puis "
                + Round(custom.Fan) + " tr/min (" + Round(custom.Cpu) + "/" + Round(custom.Gpu) + " °C).");
        }

        /// <summary>The PC really does more: watts, or FPS when the driver gives no watts.</summary>
        private static bool Differs(Stage before, Stage after) =>
            before.Watts > 0 ? after.Watts - before.Watts >= Math.Max(4, 0.07 * before.Watts) : after.Fps > 1.05 * before.Fps && before.Fps > 0;

        /// <summary>What the published curves say for these temperatures; 0 when there is none.</summary>
        private int Expected(PowerMode mode, Stage stage) => _curves.Where(c => c.Mode == mode && (c.Sensor == 4 || c.Sensor == 5))
            .Select(c => c.At((int)Math.Round(c.Sensor == 4 ? stage.Cpu : stage.Gpu))).DefaultIfEmpty(0).Max();

        private Stage Begin(string name)
        {
            _step = name;
            Save(true, Compose()); // first: the PC may switch off
            var stage = new Stage { Name = name };
            _stages.Add(stage);
            return stage;
        }

        private string WriteAll(IEnumerable<PowerRange> power, PowerMode form, Func<PowerRange, PowerMode> source)
        {
            _forms.Add(form);
            return string.Join(", ", power.Select(r =>
            {
                int value = r.Snap(r.Factory[source(r)]);
                string error = _firmware.TryPower(r.Limit, value, form);
                return r.Limit + " " + value + (error == null ? "" : " (erreur : " + error.Trim() + ")");
            }));
        }

        private string ReadAll(IEnumerable<PowerRange> power, PowerMode form) =>
            string.Join(", ", power.Select(r => r.Limit + " " + (_firmware.ReadPower(r.Limit, form)?.ToString() ?? "?")));

        /// <summary>Everything as the factory made it. The PC ends in ECO, unless the user has just chosen another mode.</summary>
        private void PutBack(bool keepMode = false)
        {
            try
            {
                _cap.Restore();
                _meter.LimitMhz(0);
                _around.ResumeLenovo(afterCrash: false);
            }
            finally
            {
                if (_firmware != null)
                {
                    var mode = _firmware.ReadMode();
                    var power = _firmware.ReadPowerRanges().Where(r => Array.IndexOf(Tried, r.Limit) >= 0 && r.Factory.ContainsKey(PowerMode.Eco)).ToArray();
                    // Without the mode in the identifier, a value goes to the mode in use.
                    foreach (var form in _forms.Where(f => f == PowerMode.Eco || mode == PowerMode.Eco).ToArray()) WriteAll(power, form, r => PowerMode.Eco);
                    _forms.Clear();
                    if (!keepMode && (mode == PowerMode.Eco || mode == PowerMode.Balanced || mode == PowerMode.Custom))
                    {
                        // Leaving a mode and coming back loads its factory values.
                        if (mode != PowerMode.Balanced) _firmware.ChangeMode(PowerMode.Balanced);
                        _firmware.ChangeMode(_expected = PowerMode.Eco);
                    }
                }
            }
        }

        private static double Mean(IEnumerable<double?> values) => values.Where(v => v.HasValue).Select(v => v.Value).DefaultIfEmpty(0).Average();

        private static void Fill(Stage stage, List<Sample> all, int last)
        {
            var end = all.Skip(Math.Max(0, all.Count - last)).ToArray();
            stage.Cpu = end.Average(s => s.Cpu);
            stage.Gpu = end.Average(s => s.Gpu);
            stage.Fan = end.Average(s => s.Fan);
            stage.Fps = end.Average(s => s.Fps);
            stage.Spread = Math.Sqrt(end.Average(s => (s.Fps - stage.Fps) * (s.Fps - stage.Fps)));
            stage.Watts = Mean(end.Select(s => (double?)s.Watts));
            stage.GpuMhz = Mean(end.Select(s => (double?)s.GpuMhz));
            stage.CpuMhz = Mean(end.Select(s => s.CpuMhz));
            stage.Course = string.Join(" ", all.Where((s, i) => i % 15 == 14).Select(s => s.Cpu + "/" + s.Gpu + "/" + s.Fan + "/" + (s.Watts?.ToString() ?? "?")));
        }

        /// <summary>One value per second; starts again when the game was left meanwhile.</summary>
        private IEnumerable<bool> Take(Stage stage, int settle, int seconds)
        {
            _interrupted = false;
            var all = new List<Sample>();
            while (all.Count < settle + seconds)
            {
                yield return true;
                if (_interrupted) all.Clear();
                else all.Add(_now);
                _interrupted = false;
            }
            Fill(stage, all, seconds);
        }

        /// <summary>Until the temperatures and the fans are stable.</summary>
        private IEnumerable<bool> Hold(Stage stage, int least, int most)
        {
            const int Window = 30;
            _interrupted = false;
            var all = new List<Sample>();
            while (all.Count < most)
            {
                yield return true;
                if (_interrupted) all.Clear();
                else all.Add(_now);
                _interrupted = false;
                if (_hot >= 5) break; // it says enough
                if (all.Count >= least && Math.Abs(Trend(all, Window, s => (s.Cpu + s.Gpu) / 2.0)) < 0.6 && Math.Abs(Trend(all, Window, s => s.Fan)) < 60) break;
            }
            Fill(stage, all, Window);
        }

        /// <summary>Second half of the last values compared with the first one.</summary>
        private static double Trend(List<Sample> all, int window, Func<Sample, double> value)
        {
            var end = all.Skip(all.Count - window).Select(value).ToArray();
            return end.Skip(window / 2).Average() - end.Take(window / 2).Average();
        }

        private static string Round(double value) => Math.Round(value).ToString();

        private static string Rpm(int value) => value == 0 ? "?" : value.ToString();

        private static string Signed(double value) => (value >= 0 ? "+" : "") + Math.Round(value);

        private string Compose()
        {
            var text = new StringBuilder();
            void Line(string line) => text.Append(line).Append("\r\n");
            Line(_part == EcoTestPart.Power ? "=== TEST 1 : PUISSANCES ET VENTILATEUR ===" : "=== TEST 2 : LIMITEUR À 60 FPS ===");
            Line("");
            Line("VERDICT");
            if (_verdict.Count == 0) Line("Pas de verdict. Étape en cours : " + _step);
            foreach (string line in _verdict) Line("- " + line);
            Line("");
            Line("PC : " + _pc + ". Jeu : " + (_game ?? "aucun") + (_gameError == null ? "" : ". FPS non lus : " + _gameError) + ".");
            Line("");
            Line("MESURES (moyennes de la fin de chaque étape ; entre crochets, toutes les 15 s : °C processeur/°C carte/tr/min/W carte)");
            foreach (var s in _stages.Where(s => s.Cpu > 0))
                Line("- " + s.Name + " : " + Round(s.Fps) + " FPS" + (s.AtSixty ? " (collés à 60)" : "") + ", carte " + Round(s.Watts) + " W " + Round(s.GpuMhz) + " MHz " + Round(s.Gpu) + " °C, processeur " + Round(s.CpuMhz) + " MHz "
                    + Round(s.Cpu) + " °C, ventilateur " + Round(s.Fan) + " (courbe publiée : ECO " + Rpm(Expected(PowerMode.Eco, s)) + ", Équilibré " + Rpm(Expected(PowerMode.Balanced, s))
                    + ", perso " + Rpm(Expected(PowerMode.Custom, s)) + ") [" + s.Course + "]");
            Line("");
            Line("NOTES");
            foreach (string note in _notes) Line("- " + note);
            if (_part != EcoTestPart.Power) return text.ToString();
            Line("");
            Line("COURBES PUBLIÉES PAR LE PC (mode 1 = ECO, 2 = Équilibré, 255 = perso ; capteur 4 = processeur, 5 = carte graphique)");
            foreach (var c in _curves.Where(c => c.Mode == PowerMode.Eco || c.Mode == PowerMode.Balanced || c.Mode == PowerMode.Custom))
                Line("- Mode " + (int)c.Mode + ", capteur " + c.Sensor + " : " + string.Join(" ", c.Celsius) + " °C -> " + string.Join(" ", c.Rpm) + " tr/min");
            return text.ToString();
        }

        private void Save(bool testing, string report)
        {
            _reports[_part] = report;
            var bytes = Encoding.UTF8.GetBytes((testing ? "Testing" : "Done") + "\r\n" + report);
            // Through to the disk: it must survive a sudden power off.
            using (var stream = new FileStream(FileOf(_part), FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private string Report => _reports.Count == 0 ? null
            : "Voici le résultat de « ECO Test » de LenovoPowerSwitch " + Updater.Current + ".\r\n"
                + "Question : peut-on garder la courbe de ventilation du mode ECO en changeant d'autres réglages, et enlever son limiteur à 60 FPS ? Analyse ce résultat et propose la suite pour le programme.\r\n\r\n"
                + string.Join("\r\n", _reports.OrderBy(r => r.Key).Select(r => r.Value));

        public EcoTestStatus Describe() => !_active ? null : new EcoTestStatus
        {
            Running = _run != null ? _part : EcoTestPart.None, WaitsForGame = _run != null && (_game == null || _interrupted), Step = _step, Game = _game, Fps = _reading.Fps,
            Progress = Math.Min(0.99, _done / (double)Math.Max(_planned, _done + 20)), SecondsLeft = Math.Max(20, _planned - _done),
            Report = _run == null ? Report : null,
        };
    }
}
