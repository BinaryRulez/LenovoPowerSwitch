using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// The right part of the window: fan speed, temperature and power limits of the current mode, and what is applied.
    /// The power limits can only be changed in the "Perso" mode; in the others, they show the factory values.
    /// </summary>
    internal sealed class TargetPanel : Panel
    {
        private const int FirstRow = 82, RowHeight = 30;
        private static readonly Color Warning = Color.FromArgb(255, 190, 110);

        /// <summary>A name, a slider and its value.</summary>
        private sealed class Row
        {
            public TrackBar Slider;
            public Label Name, Value;
            public PowerLimit Limit;
            public PowerRange Range;
        }

        private readonly float _scale;
        private readonly CheckBox _switch;
        private readonly Row _fan, _celsius;
        private readonly List<Row> _power = new List<Row>();
        private readonly List<Button> _copies = new List<Button>();
        private readonly Label[] _names = new Label[5], _values = new Label[5];
        private readonly Label _title, _copy, _note;
        private readonly ToolTip _help = new ToolTip { AutoPopDelay = 15000 };
        private readonly Timer _settle = new Timer { Interval = 700 }; // a moving slider is applied once it rests
        private readonly List<Font> _fonts = new List<Font>();
        private readonly Dictionary<PowerMode, Target> _targets = PowerModes.Targets.ToDictionary(mode => mode, mode => new Target { Mode = mode }.Checked());
        private PowerMode _mode = PowerMode.Performance;
        private int[] _ladder;
        private IReadOnlyList<PowerRange> _ranges = new PowerRange[0];
        private AppliedPower[] _applied = new AppliedPower[0];
        private bool _active, _showing;
        private DateTime _asked;

        public event Action<Target> Requested;
        public event Action StopRequested;

        public TargetPanel(float scale)
        {
            _scale = scale;
            BackColor = SwitchForm.Card;
            DoubleBuffered = true;

            _title = AddLabel("", "Segoe UI Semibold", 12.5f, 14, 9, 230, 26, Color.White);
            _switch = new CheckBox
            {
                Appearance = Appearance.Button, AutoCheck = false, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter,
                Bounds = Area(260, 10, 98, 28), Font = NewFont("Segoe UI", 9), ForeColor = Color.White,
            };
            _switch.FlatAppearance.BorderSize = 0;
            _switch.Click += (s, e) =>
            {
                _asked = DateTime.UtcNow;
                bool start = !_active;
                ShowSwitch(start);
                if (start) Requested?.Invoke(Target);
                else StopRequested?.Invoke();
            };
            Controls.Add(_switch);

            _copy = AddLabel("", "Segoe UI", 9, 14, 50, 344, 20, SwitchForm.Muted);
            foreach (var mode in PowerModes.All)
            {
                var button = new Button
                {
                    Text = mode.Name(), AccessibleName = "Copier " + mode.Name(), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(75, 83, 105), ForeColor = Color.White,
                    Bounds = Area(66 + 99 * _copies.Count, 46, 94, 26), Font = NewFont("Segoe UI", 9), Visible = false,
                };
                button.FlatAppearance.BorderSize = 0;
                button.Click += (s, e) => Copy(mode);
                _help.SetToolTip(button, "Reprend les puissances d'usine du mode " + mode.Name());
                _copies.Add(button);
                Controls.Add(button);
            }

            _fan = AddRow("Vitesse du ventilateur", "Vitesse que le ventilateur garde. Il ne descend pas en dessous.", 1, FanTable.Levels, 1);
            _celsius = AddRow("Chaleur processeur", "Température maximale du processeur", Target.MinCelsius, Target.MaxCelsius, 5);
            AddPower(PowerLimit.GpuPower, "Puissance carte graph.", "Puissance maximale de la carte graphique : le réglage qui joue le plus sur les FPS et la chaleur");
            AddPower(PowerLimit.GpuTemperature, "Chaleur carte graph.", "Température maximale de la carte graphique");
            AddPower(PowerLimit.GpuDynamicBoost, "Dynamic Boost", "Puissance que la carte graphique peut prendre en plus quand le processeur en laisse");
            AddPower(PowerLimit.GpuOffsetOnMains, "Marge sur secteur", "Puissance totale ajoutée à la carte graphique quand le PC est branché");
            AddPower(PowerLimit.GpuToCpu, "Cédée au processeur", "Puissance que la carte graphique peut céder au processeur : autant de moins pour les FPS");
            AddPower(PowerLimit.CpuInGame, "Processeur en jeu", "Puissance du processeur quand la carte graphique travaille");
            AddPower(PowerLimit.CpuSustained, "Processeur seul", "Puissance continue du processeur quand la carte graphique ne travaille pas");
            AddPower(PowerLimit.CpuBoost, "Processeur en pointe", "Puissance du processeur pendant quelques secondes");
            AddPower(PowerLimit.CpuPeak, "Processeur, pic", "Puissance du processeur pendant un très court instant");

            AddLabel("En ce moment", "Segoe UI Semibold", 9.5f, 14, 416, 344, 20, Color.White);
            for (int i = 0; i < _names.Length; i++)
            {
                _names[i] = AddLabel("", "Segoe UI", 9, 14, 438 + 21 * i, 90, 20, SwitchForm.Muted);
                _values[i] = AddLabel("", "Segoe UI", 9, 106, 438 + 21 * i, 262, 20, Color.White);
            }
            _note = AddLabel("", "Segoe UI", 8.5f, 14, 545, 350, 40, Warning);

            _settle.Tick += (s, e) =>
            {
                _settle.Stop();
                ShowTarget(); // the sliders go to the values really allowed
                if (_active) Requested?.Invoke(Target);
            };
            ShowSwitch(false);
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Rectangle Area(int x, int y, int width, int height) => new Rectangle(Px(x), Px(y), Px(width), Px(height));

        private Font NewFont(string family, float points)
        {
            var font = new Font(family, points * _scale * 96 / 72, GraphicsUnit.Pixel);
            _fonts.Add(font);
            return font;
        }

        private Label AddLabel(string text, string family, float points, int x, int y, int width, int height, Color color)
        {
            var label = new Label { Text = text, Bounds = Area(x, y, width, height), Font = NewFont(family, points), ForeColor = color, UseMnemonic = false };
            Controls.Add(label);
            return label;
        }

        private Row AddRow(string name, string help, int minimum, int maximum, int step)
        {
            int y = FirstRow + RowHeight * ((_celsius == null ? _fan == null ? 0 : 1 : 2) + _power.Count);
            var row = new Row
            {
                Name = AddLabel(name, "Segoe UI", 9, 14, y + 4, 144, 20, Color.White),
                Value = AddLabel("", "Segoe UI", 9, 280, y + 4, 88, 20, Color.White),
                Slider = new TrackBar
                {
                    AutoSize = false, Bounds = Area(156, y, 124, 28), Minimum = minimum, Maximum = maximum, TickStyle = TickStyle.None,
                    SmallChange = 1, LargeChange = step, BackColor = SwitchForm.Card, AccessibleName = name,
                },
            };
            _help.SetToolTip(row.Name, help);
            _help.SetToolTip(row.Slider, help);
            row.Slider.ValueChanged += (s, e) =>
            {
                if (!_showing) Changed(row);
            };
            Controls.Add(row.Slider);
            return row;
        }

        private void AddPower(PowerLimit limit, string name, string help)
        {
            var row = AddRow(name, help, 0, 1, 1);
            row.Limit = limit;
            row.Name.Visible = row.Value.Visible = row.Slider.Visible = false; // until the PC gives its range
            _power.Add(row);
        }

        private void Changed(Row changed)
        {
            var target = Target;
            target.FanLevel = _fan.Slider.Value;
            target.Celsius = _celsius.Slider.Value;
            if (changed.Range != null)
            {
                var power = Plan().Where(p => Array.IndexOf(PowerPlan.Adjustable, p.Key) >= 0).ToDictionary(p => p.Key, p => p.Value);
                int value = power[changed.Limit] = changed.Range.Snap(changed.Slider.Value);
                // The slider that moves wins: the sustained power cannot be above the boost, nor the boost above the peak.
                if (changed.Limit == PowerLimit.CpuPeak) AtMost(power, PowerLimit.CpuBoost, value);
                if (changed.Limit == PowerLimit.CpuPeak || changed.Limit == PowerLimit.CpuBoost) AtMost(power, PowerLimit.CpuSustained, value);
                target.Power = power;
            }
            _targets[_mode] = target;
            ShowTexts();
            _settle.Stop();
            _settle.Start();
        }

        private void AtMost(Dictionary<PowerLimit, int> power, PowerLimit limit, int most)
        {
            if (power.TryGetValue(limit, out int value) && value > most) power[limit] = _power.First(row => row.Limit == limit).Range.Snap(most);
        }

        private void Copy(PowerMode mode)
        {
            var target = Target;
            target.Copied = mode;
            target.Power = null;
            _targets[_mode] = target;
            _settle.Stop();
            ShowTarget();
            if (_active) Requested?.Invoke(Target);
        }

        private Dictionary<PowerLimit, int> Plan() => PowerPlan.For(Target, _ranges);

        /// <summary>The values of the mode shown.</summary>
        public Target Target => _targets[_mode];

        public Target TargetOf(PowerMode mode) => _targets[mode];

        public void SetTargets(IEnumerable<Target> targets)
        {
            foreach (var target in targets) _targets[target.Mode] = target.Checked();
            ShowMode(_mode);
        }

        private void ShowMode(PowerMode mode)
        {
            _settle.Stop(); // it belonged to the other mode
            _mode = mode;
            _title.Text = _switch.AccessibleName = mode.CustomName();
            bool own = mode == PowerMode.Custom;
            _copy.Text = own ? "Copier" : "Puissances d'usine. Pour les changer : mode Perso.";
            _copy.Width = Px(own ? 50 : 344);
            foreach (var button in _copies) button.Visible = own;
            ShowTarget();
        }

        private void ShowTarget()
        {
            _showing = true;
            _fan.Slider.Value = Target.FanLevel;
            _celsius.Slider.Value = Target.Celsius;
            var plan = Plan();
            foreach (var row in _power)
            {
                row.Slider.Enabled = _mode == PowerMode.Custom;
                if (row.Range != null && plan.TryGetValue(row.Limit, out int value)) row.Slider.Value = value;
            }
            _showing = false;
            ShowTexts();
        }

        private void ShowTexts()
        {
            _fan.Value.Text = _ladder == null ? "niveau " + _fan.Slider.Value : SwitchForm.Rpm(_ladder[_fan.Slider.Value - 1]);
            _celsius.Value.Text = _celsius.Slider.Value + " °C";
            var plan = Plan();
            for (int i = 0; i < _copies.Count; i++)
            {
                // Coloured when the values are exactly the ones of that mode, however they were set.
                var factory = PowerPlan.For(new Target { Mode = PowerModes.All[i] }, _ranges);
                bool same = plan.Count > 0 && plan.All(p => factory[p.Key] == p.Value);
                _copies[i].BackColor = same ? PowerModes.All[i].Color() : Color.FromArgb(75, 83, 105);
            }
            foreach (var row in _power)
            {
                string text = plan.TryGetValue(row.Limit, out int value) ? value + (row.Limit == PowerLimit.GpuTemperature ? " °C" : " W") : "—";
                var applied = _applied.FirstOrDefault(a => a.Limit == row.Limit);
                bool refused = _active && applied.Refused;
                SetText(row.Value, text + (!_active || applied.Limit == 0 || !applied.Read.HasValue ? "" : refused ? "  ≠ " + applied.Read : "  OK"));
                row.Value.ForeColor = refused ? Warning : _mode == PowerMode.Custom ? Color.White : SwitchForm.Muted;
                row.Name.ForeColor = _mode == PowerMode.Custom ? Color.White : SwitchForm.Muted;
            }
        }

        private void ShowSwitch(bool active)
        {
            _active = active;
            _switch.Checked = active;
            _switch.Text = active ? "Désactiver" : "Activer";
            _switch.BackColor = _switch.FlatAppearance.CheckedBackColor = active ? _mode.Color() : Color.FromArgb(75, 83, 105);
        }

        public void ShowStatus(Status status)
        {
            if (_ladder == null && status.FanLadder != null)
            {
                _ladder = status.FanLadder;
                _ranges = status.PowerRanges;
                _showing = true;
                foreach (var row in _power)
                {
                    row.Range = _ranges.FirstOrDefault(r => r.Limit == row.Limit);
                    if (row.Range == null) continue;
                    row.Slider.Maximum = row.Range.Max;
                    row.Slider.Minimum = row.Range.Min;
                    row.Slider.SmallChange = Math.Max(1, row.Range.Step);
                    row.Slider.LargeChange = Math.Max(5, row.Range.Step);
                    row.Name.Visible = row.Value.Visible = row.Slider.Visible = true;
                }
                _showing = false;
                ShowTarget();
            }
            var target = status.Target;
            _applied = target?.Power ?? new AppliedPower[0];
            var mode = target?.Target.Mode ?? status.ShownMode;
            if (mode != _mode && _targets.ContainsKey(mode))
            {
                ShowMode(mode);
                ShowSwitch(target != null);
            }
            // Right after a click, the reading may still be the one from before.
            if ((target != null) == _active || (DateTime.UtcNow - _asked).TotalSeconds > 4) ShowSwitch(target != null);
            _switch.Enabled = status.Error == null && (status.PluggedIn || target != null);
            ShowTexts();

            if (target == null || target.Paused)
            {
                Show(0, "Aucun réglage en place", "");
                for (int line = 1; line < _names.Length; line++) Show(line, "", "");
                ShowNote(target != null ? "En pause sur batterie. Reprend dès que le PC est branché." : status.PluggedIn ? "" : "Disponible sur secteur uniquement.", Warning);
                return;
            }
            Show(0, "Processeur", (target.LimitMhz == 0 ? "aucune limite" : SwitchForm.Ghz(target.LimitMhz) + " maximum")
                + (target.Mhz.HasValue ? " (mesuré : " + SwitchForm.Ghz(target.Mhz.Value) + ")" : ""));
            Show(1, "À cause de", target.Constraint == Constraint.None ? "rien, il est libre"
                : target.Constraint == Constraint.Fan ? "le ventilateur (" + target.Ceiling + " °C à ne pas dépasser)"
                : "la température (" + target.Target.Celsius + " °C)");
            Show(2, "Ventilateur", SwitchForm.Rpm(target.TargetRpm) + " minimum" + (status.Fan.HasValue ? " (mesuré : " + status.Fan.Value.ToString("N0", SwitchForm.French) + ")" : ""));
            bool pilot = target.GpuLimitWatts.HasValue;
            Show(3, pilot ? "Carte graph." : "", pilot ? target.GpuLimitWatts + " W maximum" + (target.GpuWatts.HasValue ? " (mesuré : " + target.GpuWatts + " W)" : "") : "");
            Show(4, pilot ? "À cause de" : "", !pilot ? "" : target.GpuLimitWatts == target.GpuMaxWatts ? "ton réglage"
                : (target.GpuHeldByTemperature ? "sa température" : "le ventilateur") + " (" + target.GpuMaxWatts + " W autorisés)");

            var refused = target.Power.Where(p => p.Refused).ToArray();
            if (target.CannotHold) ShowNote("Impossible à tenir, même au minimum. La carte graphique chauffe sans doute trop : monte le ventilateur.", Warning);
            else if (refused.Length > 0) ShowNote("≠ : ton PC garde une autre valeur que celle demandée. Ferme Lenovo Vantage s'il est ouvert.", Warning);
            else ShowNote(target.Power.Any(p => p.Read.HasValue) ? "OK : valeur relue dans le PC." : "", SwitchForm.Muted);
        }

        private void ShowNote(string text, Color color)
        {
            _note.ForeColor = color;
            SetText(_note, text);
        }

        private void Show(int line, string name, string value)
        {
            _names[line].Width = Px(value == "" ? 344 : 90);
            SetText(_names[line], name);
            SetText(_values[line], value);
        }

        private static void SetText(Label label, string text)
        {
            if (label.Text != text) label.Text = text;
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
