using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// The right part of the window. In "Perso": the fan speed, "Optimiser", every limit with its measured effect, and what
    /// is applied. In the other modes: the factory values, which cannot be changed.
    /// </summary>
    internal sealed class TargetPanel : Panel
    {
        private const int FirstRow = 274, RowHeight = 25;
        private static readonly Color Warning = Color.FromArgb(255, 190, 110);
        public static readonly Color Neutral = Color.FromArgb(75, 83, 105);

        /// <summary>A name, a slider, its value and its effect.</summary>
        private sealed class Row
        {
            public TrackBar Slider;
            public Label Name, Value, Effect;
            /// <summary>0 for the frequency of the graphics card.</summary>
            public PowerLimit Limit;
            public PowerRange Range;
            public Knob? Knob;
        }

        private readonly float _scale;
        private readonly TrackBar _fan;
        private readonly TrackBar _celsius;
        private readonly CheckBox _capped, _heat;
        private readonly Button _optimise;
        private readonly Panel _bar, _done;
        private readonly List<Row> _rows = new List<Row>();
        private readonly List<Button> _copies = new List<Button>();
        private readonly List<Control> _persoOnly = new List<Control>();
        private readonly Label _title, _game, _copy, _fanValue, _capText, _celsiusValue, _price, _state, _effects, _now, _note;
        private readonly ToolTip _help = new ToolTip { AutoPopDelay = 15000 };
        private readonly Timer _settle = new Timer { Interval = 700 }; // a moving slider is applied once it rests
        private readonly List<Font> _fonts = new List<Font>();
        private Target _target = new Target { FanLevel = 6 }.Checked();
        private PowerMode _mode = PowerMode.Unknown;
        private int[] _ladder;
        private IReadOnlyList<PowerRange> _ranges = new PowerRange[0];
        private AppliedPower[] _applied = new AppliedPower[0];
        private HeatPrices _prices;
        private bool _learning, _showing, _edited;
        private DateTime _asked;

        /// <summary>False when only the fan speed or its cap has changed.</summary>
        public event Action<Target, bool> Requested;
        public event Action<bool> OptimiseRequested;

        public TargetPanel(float scale)
        {
            _scale = scale;
            BackColor = SwitchForm.Card;
            DoubleBuffered = true;

            _title = AddLabel("", 12.5f, true, 14, 9, 200, 26, Color.White);
            _game = AddLabel("", 9, false, 214, 14, 272, 20, SwitchForm.Muted);
            _game.TextAlign = ContentAlignment.TopRight;

            _persoOnly.Add(AddLabel("Ventilateur", 10, true, 14, 46, 90, 22, Color.White));
            _fan = AddSlider("Ventilateur", 106, 44, 170, 1, FanTable.Levels);
            _help.SetToolTip(_fan, "La vitesse que le ventilateur garde. Le programme baisse la puissance pour qu'il ne la dépasse pas.");
            _fan.ValueChanged += (s, e) => Changed(null);
            _fanValue = AddLabel("", 10, true, 280, 46, 206, 22, Color.White);
            _capped = new CheckBox { Bounds = Area(17, 74, 240, 22), Font = NewFont(9, false), ForeColor = Color.White, UseMnemonic = false };
            _help.SetToolTip(_capped, "Le ventilateur ne va jamais plus vite, même quand le PC chauffe. Le programme surveille la chaleur à sa place.");
            _capped.CheckedChanged += (s, e) => Changed(null);
            Controls.Add(_capped);
            _capText = AddLabel("", 9, false, 260, 76, 230, 20, SwitchForm.Muted);

            _heat = new CheckBox { Text = "Température max", Bounds = Area(17, 101, 150, 22), Font = NewFont(9, false), ForeColor = Color.White, UseMnemonic = false };
            _celsius = AddSlider("Température maximale", 166, 99, 110, Target.LowestCelsius, HeatLimits.HardCpu);
            _celsiusValue = AddLabel("", 10, true, 280, 101, 48, 22, Color.White);
            _price = AddLabel("", 9, false, 328, 103, 162, 20, SwitchForm.Muted);
            foreach (var control in new Control[] { _heat, _celsius }) _help.SetToolTip(control, "Ni le processeur ni la carte graphique ne doivent dépasser cette température. À droite, ce que ça coûte en FPS.");
            _heat.CheckedChanged += (s, e) => Changed(null);
            _celsius.ValueChanged += (s, e) => Changed(null);
            Controls.Add(_heat);

            _optimise = NewButton("Optimiser", 14, 130, 472, 34, 10.5f);
            _optimise.Click += (s, e) =>
            {
                _asked = DateTime.UtcNow;
                bool start = !_learning;
                ShowOptimise(start);
                OptimiseRequested?.Invoke(start);
            };
            _state = AddLabel("", 9, false, 14, 170, 474, 40, Color.White);
            _bar = new Panel { Bounds = Area(14, 210, 472, 6), BackColor = SwitchForm.Background, Visible = false };
            _done = new Panel { Bounds = new Rectangle(0, 0, 0, Px(6)), BackColor = PowerMode.Custom.Color() };
            _bar.Controls.Add(_done);
            Controls.Add(_bar);

            _copy = AddLabel("Copier", 9, false, 14, 228, 52, 20, SwitchForm.Muted);
            foreach (var mode in PowerModes.All)
            {
                var button = NewButton(mode.Name(), 66 + 100 * _copies.Count, 223, 96, 26, 9);
                button.AccessibleName = "Copier " + mode.Name();
                button.Click += (s, e) => Copy(mode);
                _help.SetToolTip(button, "Reprend les puissances d'usine du mode " + mode.Name());
                _copies.Add(button);
            }
            _effects = AddLabel("Si tu le baisses :", 9, false, 356, 252, 132, 20, SwitchForm.Muted);
            _persoOnly.AddRange(new Control[] { _fan, _fanValue, _capped, _capText, _heat, _celsius, _celsiusValue, _price, _optimise, _state });

            AddRow(0, "Fréquence carte graph.", "Fréquence maximale de la carte graphique");
            AddRow(PowerLimit.GpuPower, "Puissance carte graph.", "Puissance maximale de la carte graphique");
            AddRow(PowerLimit.GpuTemperature, "Chaleur carte graph.", "Température maximale de la carte graphique");
            AddRow(PowerLimit.GpuDynamicBoost, "Dynamic Boost", "Puissance que la carte graphique peut prendre en plus quand le processeur en laisse");
            AddRow(PowerLimit.GpuOffsetOnMains, "Marge sur secteur", "Puissance totale ajoutée à la carte graphique quand le PC est branché");
            AddRow(PowerLimit.GpuToCpu, "Cédée au processeur", "Puissance que la carte graphique peut céder au processeur");
            AddRow(PowerLimit.CpuInGame, "Processeur en jeu", "Puissance du processeur quand la carte graphique travaille");
            AddRow(PowerLimit.CpuSustained, "Processeur seul", "Puissance continue du processeur quand la carte graphique ne travaille pas. Son effet est mesuré avec la pointe et le pic.");
            AddRow(PowerLimit.CpuBoost, "Processeur en pointe", "Puissance du processeur pendant quelques secondes");
            AddRow(PowerLimit.CpuPeak, "Processeur, pic", "Puissance du processeur pendant un très court instant");
            AddRow(PowerLimit.CpuTemperature, "Chaleur processeur", "Température maximale du processeur");

            int below = FirstRow + 11 * RowHeight + 4;
            _now = AddLabel("", 9, false, 14, below, 474, 56, Color.White);
            _note = AddLabel("", 8.5f, false, 14, below + 58, 474, 36, Warning);

            _settle.Tick += (s, e) =>
            {
                _settle.Stop();
                _asked = DateTime.UtcNow;
                ShowTarget(); // the sliders go to the values really allowed
                Requested?.Invoke(_target, _edited);
                _edited = false;
            };
        }

        public static string NameOf(Knob knob)
        {
            switch (knob)
            {
                case Knob.GpuClock: return "fréquence carte graphique";
                case Knob.GpuPower: return "puissance carte graphique";
                case Knob.GpuDynamicBoost: return "Dynamic Boost";
                case Knob.GpuOffset: return "marge sur secteur";
                case Knob.GpuToCpu: return "puissance cédée au processeur";
                case Knob.CpuInGame: return "processeur en jeu";
                default: return "processeur seul";
            }
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Rectangle Area(int x, int y, int width, int height) => new Rectangle(Px(x), Px(y), Px(width), Px(height));

        private Font NewFont(float points, bool strong)
        {
            var font = new Font(strong ? "Segoe UI Semibold" : "Segoe UI", points * _scale * 96 / 72, GraphicsUnit.Pixel);
            _fonts.Add(font);
            return font;
        }

        private Label AddLabel(string text, float points, bool strong, int x, int y, int width, int height, Color color)
        {
            var label = new Label { Text = text, Bounds = Area(x, y, width, height), Font = NewFont(points, strong), ForeColor = color, UseMnemonic = false };
            Controls.Add(label);
            return label;
        }

        private Button NewButton(string text, int x, int y, int width, int height, float points)
        {
            var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = Neutral, ForeColor = Color.White, Bounds = Area(x, y, width, height), Font = NewFont(points, points > 10) };
            button.FlatAppearance.BorderSize = 0;
            Controls.Add(button);
            return button;
        }

        private TrackBar AddSlider(string name, int x, int y, int width, int minimum, int maximum)
        {
            var slider = new TrackBar
            {
                AutoSize = false, Bounds = Area(x, y, width, 25), Minimum = minimum, Maximum = maximum, TickStyle = TickStyle.None,
                SmallChange = 1, LargeChange = 1, BackColor = SwitchForm.Card, AccessibleName = name,
            };
            Controls.Add(slider);
            return slider;
        }

        private void AddRow(PowerLimit limit, string name, string help)
        {
            int y = FirstRow + RowHeight * _rows.Count;
            var row = new Row
            {
                Limit = limit, Name = AddLabel(name, 9, false, 14, y + 3, 144, 20, Color.White), Slider = AddSlider(name, 156, y, 120, 0, 1),
                Value = AddLabel("", 9, false, 278, y + 3, 78, 20, Color.White), Effect = AddLabel("", 9, false, 356, y + 3, 132, 20, SwitchForm.Muted),
            };
            foreach (var knob in Knobs.All) if ((knob.Limit() ?? 0) == limit) row.Knob = knob;
            _help.SetToolTip(row.Name, help);
            _help.SetToolTip(row.Slider, help);
            row.Slider.ValueChanged += (s, e) => Changed(row);
            _rows.Add(row);
            Show(row, false); // until the PC gives its range
        }

        private static void Show(Row row, bool visible) => row.Name.Visible = row.Value.Visible = row.Slider.Visible = row.Effect.Visible = visible;

        private void Changed(Row changed)
        {
            if (_showing) return;
            var target = _target;
            target.FanLevel = _fan.Value;
            target.Capped = _capped.Checked;
            target.LimitsHeat = _heat.Checked;
            target.MaxCelsius = _celsius.Value;
            if (changed?.Range != null)
            {
                var power = Plan();
                int value = power[changed.Limit] = changed.Range.Snap(changed.Slider.Value);
                // The slider that moves wins: the sustained power cannot be above the boost, nor the boost above the peak.
                if (changed.Limit == PowerLimit.CpuPeak) AtMost(power, PowerLimit.CpuBoost, value);
                if (changed.Limit == PowerLimit.CpuPeak || changed.Limit == PowerLimit.CpuBoost) AtMost(power, PowerLimit.CpuSustained, value);
                target.Power = power;
            }
            else if (changed != null) target.GpuMhz = changed.Slider.Value == changed.Slider.Maximum ? 0 : changed.Slider.Value * 15;
            _target = target;
            _edited |= changed != null;
            ShowTexts();
            // Painted now: Windows only paints when the mouse rests, and a gaming mouse hardly ever does while it drags a slider.
            foreach (var label in new[] { _fanValue, _celsiusValue, _price }) label.Update();
            foreach (var row in _rows) row.Value.Update();
            _settle.Stop();
            _settle.Start();
        }

        private void AtMost(Dictionary<PowerLimit, int> power, PowerLimit limit, int most)
        {
            if (power.TryGetValue(limit, out int value) && value > most) power[limit] = _ranges.First(r => r.Limit == limit).Snap(most);
        }

        private void Copy(PowerMode mode)
        {
            _target.Copied = mode;
            _target.Power = PowerPlan.Factory(mode, _ranges);
            _target.GpuMhz = 0;
            _settle.Stop();
            _asked = DateTime.UtcNow;
            ShowTarget();
            _edited = false;
            Requested?.Invoke(_target, true);
        }

        private Dictionary<PowerLimit, int> Plan() => PowerPlan.For(_target, _ranges);

        public Target Target => _target;

        public void SetTarget(Target target)
        {
            _target = target.Checked();
            ShowTarget();
        }

        private bool Own => _mode == PowerMode.Custom;

        private void ShowMode(PowerMode mode)
        {
            _settle.Stop();
            _edited = false;
            _mode = mode;
            _title.Text = mode.Name();
            foreach (var control in _persoOnly) control.Visible = Own;
            foreach (var button in _copies) button.Visible = Own;
            _effects.Visible = Own;
            _copy.Bounds = Own ? Area(14, 228, 52, 20) : Area(14, 46, 474, 20);
            SetText(_copy, Own ? "Copier" : Array.IndexOf(PowerModes.All, mode) < 0 ? "" : "Réglages d'usine. Pour les changer : mode Perso.");
            ShowTarget();
        }

        private void ShowTarget()
        {
            _showing = true;
            _target = _target.Checked();
            _fan.Value = _target.FanLevel;
            _capped.Checked = _target.Capped;
            _heat.Checked = _target.LimitsHeat;
            _celsius.Value = _target.MaxCelsius;
            var plan = Shown();
            foreach (var row in _rows)
            {
                row.Slider.Enabled = Own && !_learning;
                if (row.Range != null && plan.TryGetValue(row.Limit, out int value)) row.Slider.Value = value;
                if (row.Limit == 0) row.Slider.Value = !Own || _target.GpuMhz == 0 ? row.Slider.Maximum : Math.Max(row.Slider.Minimum, Math.Min(row.Slider.Maximum, _target.GpuMhz / 15));
            }
            _fan.Enabled = _capped.Enabled = _heat.Enabled = _celsius.Enabled = !_learning;
            foreach (var button in _copies) button.Enabled = !_learning;
            _showing = false;
            ShowTexts();
        }

        /// <summary>The values of the mode shown.</summary>
        private Dictionary<PowerLimit, int> Shown() => Own ? Plan() : PowerPlan.Factory(_mode, _ranges);

        private void ShowTexts()
        {
            SetText(_celsiusValue, _celsius.Value + " °C");
            SetText(_price, Price());
            if (_ladder != null)
            {
                SetText(_fanValue, SwitchForm.Rpm(_ladder[Math.Min(_fan.Value, _capped.Checked ? FanTable.CapLevel : FanTable.Levels) - 1]));
                SetText(_capped, "Jamais plus de " + SwitchForm.Rpm(_ladder[FanTable.CapLevel - 1]));
            }
            var plan = Shown();
            for (int i = 0; i < _copies.Count; i++)
            {
                // Coloured when the values are exactly the ones of that mode, however they were set.
                var factory = PowerPlan.Factory(PowerModes.All[i], _ranges);
                bool same = plan.Count > 0 && _target.GpuMhz == 0 && plan.All(p => factory[p.Key] == p.Value);
                _copies[i].BackColor = same ? PowerModes.All[i].Color() : Neutral;
            }
            foreach (var row in _rows)
            {
                string text = "—";
                if (row.Limit == 0) text = row.Slider.Value == row.Slider.Maximum ? "libre" : row.Slider.Value * 15 + " MHz";
                else if (plan.TryGetValue(row.Limit, out int value)) text = value + (row.Limit == PowerLimit.GpuTemperature || row.Limit == PowerLimit.CpuTemperature ? " °C" : " W");
                var applied = _applied.FirstOrDefault(a => a.Limit == row.Limit);
                bool refused = Own && row.Limit != 0 && applied.Refused;
                SetText(row.Value, text + (refused ? "  ≠ " + applied.Read : ""));
                row.Value.ForeColor = refused ? Warning : Own ? Color.White : SwitchForm.Muted;
                row.Name.ForeColor = Own ? Color.White : SwitchForm.Muted;
            }
        }

        private void ShowOptimise(bool learning)
        {
            _learning = learning;
            SetText(_optimise, learning ? "Arrêter" : "Optimiser");
            _optimise.BackColor = learning ? Neutral : PowerMode.Custom.Color();
        }

        private void ReadRanges(Status status)
        {
            _ladder = status.FanLadder;
            _ranges = status.PowerRanges;
            _showing = true;
            foreach (var row in _rows)
            {
                row.Range = _ranges.FirstOrDefault(r => r.Limit == row.Limit);
                int low = row.Range?.Min ?? Target.LowestGpuMhz / 15, high = row.Range?.Max ?? (status.GpuHighestMhz ?? 0) / 15;
                if (row.Limit != 0 && row.Range == null || high <= low) continue;
                row.Slider.Maximum = high;
                row.Slider.Minimum = low;
                row.Slider.SmallChange = Math.Max(1, row.Range?.Step ?? 1);
                row.Slider.LargeChange = Math.Max(5, row.Range?.Step ?? 1);
                Show(row, true);
            }
            _showing = false;
        }

        public void ShowStatus(Status status)
        {
            if (_ladder == null && status.FanLadder != null) ReadRanges(status);
            var target = status.Target != null && !status.Target.Paused ? status.Target : null;
            _applied = target?.Power ?? new AppliedPower[0];
            bool fresh = (DateTime.UtcNow - _asked).TotalSeconds < 3; // the reading may still be the one from before a click
            var shown = status.Target != null ? PowerMode.Custom : status.ShownMode;
            if (shown != _mode) ShowMode(shown);
            if (target != null && (!fresh || target.Learning == _learning)) ShowOptimise(target.Learning);
            if (target != null && !fresh && !_settle.Enabled) SetTarget(target.Target); // a game may have its own settings
            ShowTexts();
            _optimise.Enabled = target != null;
            if (!Own)
            {
                foreach (var row in _rows) SetText(row.Effect, "");
                _effects.Visible = _bar.Visible = false;
                SetText(_game, "");
                SetText(_now, "");
                SetText(_note, status.PluggedIn ? "" : "Perso est disponible sur secteur uniquement.");
                return;
            }
            if (target == null)
            {
                _bar.Visible = _effects.Visible = false;
                SetText(_state, "En pause sur batterie. Reprend dès que le PC est branché.");
                SetText(_now, "");
                SetText(_note, "");
                return;
            }

            SetText(_game, target.Game == null ? "Aucun jeu au premier plan" : target.Game + (target.Fps >= 1 ? " : " + Fps(target.Fps) : ""));
            SetText(_capText, target.Cap == CapState.Locked ? "OK, bloqué dans le PC" : target.Cap == CapState.Refused ? "Refusé par le Legion, voir en bas"
                : target.Cap == CapState.Lifted ? "Suspendu : le PC est trop chaud" : "");
            _capText.ForeColor = target.Cap > CapState.Locked ? Warning : SwitchForm.Muted;
            _prices = target.Prices;
            SetText(_price, Price());
            _bar.Visible = target.Learning;
            _done.Width = (int)(_bar.Width * target.Progress);
            SetText(_state, State(target));
            ShowEffects(target);

            SetText(_now, "Carte graphique : " + Join(status.GpuWatts + " W", status.GpuWatts.HasValue, status.GpuMhz + " MHz", status.GpuMhz.HasValue, SwitchForm.Degrees(status.Gpu))
                + "\nProcesseur : " + Join("", false, status.Mhz.HasValue ? SwitchForm.Ghz(status.Mhz.Value) : "", status.Mhz.HasValue, SwitchForm.Degrees(status.Cpu))
                + "\n" + Slowed(target));
            bool refused = target.Power.Any(p => p.Refused);
            SetText(_note, target.CannotHold ? "Trop chaud, même au minimum. Baisse la qualité graphique."
                : target.Cap == CapState.Refused ? "Le Legion refuse de bloquer son ventilateur. Le programme baisse la puissance pour rester en dessous."
                : refused ? "≠ : le PC garde une autre valeur. Ferme Lenovo Vantage s'il est ouvert."
                : target.CardRefuses ? "Le pilote NVIDIA refuse la limite de fréquence : elle n'est pas utilisée." : "");
        }

        private static string Join(string first, bool hasFirst, string second, bool hasSecond, string third) =>
            (hasFirst ? first + ", " : "") + (hasSecond ? second + ", " : "") + third;

        private static string Fps(double value) => Math.Round(value) + " FPS";

        private static string Slowed(TargetStatus target)
        {
            if (target.Learning) return "";
            string card = target.GpuMhzNow > 0 ? "carte graphique à " + target.GpuMhzNow + " MHz" : target.GpuWattsLess > 0 ? "carte graphique −" + target.GpuWattsLess + " W" : "";
            string processor = target.CpuWattsLess > 0 ? "processeur −" + target.CpuWattsLess + " W" : "";
            return card + processor == "" ? "Rien n'est ralenti pour le ventilateur." : "Ralenti pour le ventilateur : " + card + (card != "" && processor != "" ? ", " : "") + processor + ".";
        }

        /// <summary>What the highest temperature of the slider costs, before any trial when enough is known.</summary>
        private string Price()
        {
            if (_learning || !(_prices?.Free is double free)) return "";
            var (fps, tried) = _prices.At(_celsius.Value);
            if (!(fps is double cool)) return "Sans doute impossible";
            double lost = Math.Round(free) - Math.Round(cool);
            return lost <= 0 ? "Aucun FPS perdu" : (tried ? "" : "≈ ") + Math.Round(cool) + " FPS au lieu de " + Math.Round(free);
        }

        private string State(TargetStatus target)
        {
            if (target.WaitsForGame) return "Mets le jeu au premier plan, sur une scène fixe." + (target.Progress > 0 ? "\n" + Math.Round(100 * target.Progress) + " % appris" : "\nEnlève V-Sync et la limite de FPS du jeu. Compte 20 min environ.");
            if (target.Learning)
                return target.Step + "\n" + Math.Round(100 * target.Progress) + " % appris, encore " + target.MinutesLeft + " min environ";
            if (target.Message != null) return target.Message;
            string impossible = target.Impossible(_ladder);
            if (impossible != "" && !target.Exact) return impossible + SwitchForm.Rpm(_ladder[target.Level - 1]) + (target.Most > 0 ? ", " + target.Most + " °C" : "") + ".\nClique sur Optimiser pour avoir le plus de FPS.";
            if (target.Result == null) return "Lance un jeu sur une scène fixe, puis clique sur Optimiser.\nLe programme cherche le plus de FPS pour ce ventilateur.";
            if (!target.Exact) return "Pas encore optimisé pour ces choix. Clique sur Optimiser.\nEn attendant, Perso ralentit le PC si besoin.";
            string of = target.InUse != null && target.InUse.Game != target.Game ? "Optimisé pour " + target.InUse.Game + " : " : "Optimisé pour ce jeu : ";
            return target.Result.Fps == 0 ? "Réglages de ce jeu, modifiés à la main." : (impossible != "" ? impossible : of) + Fps(target.Result.Fps) + " à " + SwitchForm.Rpm(target.Result.Rpm)
                + "\nCarte graphique " + Math.Round(target.Result.Gpu) + " °C, processeur " + Math.Round(target.Result.Cpu) + " °C pendant la mesure";
        }

        private void ShowEffects(TargetStatus target)
        {
            var profile = target.Profile?.Learnt == true ? target.Profile : null;
            _effects.Visible = profile != null;
            foreach (var row in _rows)
            {
                string text = "";
                if (profile != null && row.Knob is Knob knob && profile.Trials.TryGetValue(knob, out var trials))
                {
                    Trial low = trials[0], high = trials[trials.Count - 1];
                    double fps = Math.Round((low.Share - high.Share) * profile.BaseFps), heat = Math.Round(knob >= Knob.CpuInGame ? low.Cpu - high.Cpu : low.Gpu - high.Gpu);
                    text = fps == 0 && heat == 0 ? "aucun effet" : Signed(fps) + " FPS, " + Signed(heat) + " °C";
                    _help.SetToolTip(row.Effect, "Mesuré dans ce jeu, de " + high.Value + " à " + low.Value + (knob == Knob.GpuClock ? " MHz" : " W")
                        + ". Température " + (knob >= Knob.CpuInGame ? "du processeur." : "de la carte graphique."));
                }
                SetText(row.Effect, text);
            }
        }

        private static string Signed(double value) => value < 0 ? "−" + -value : value > 0 ? "+" + value : "0";

        private static void SetText(Control control, string text)
        {
            if (control.Text != text) control.Text = text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _settle.Dispose();
                _help.Dispose();
                foreach (var font in _fonts) font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
