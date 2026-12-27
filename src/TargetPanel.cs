using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>The right part of the window: fan speed and temperature to hold, and the limits applied for that.</summary>
    internal sealed class TargetPanel : Panel
    {
        private readonly float _scale;
        private readonly CheckBox _switch;
        private readonly TrackBar _fan, _celsius;
        private readonly Label _fanText, _celsiusText;
        private readonly Label[] _names = new Label[4], _values = new Label[4];
        private readonly Label _title, _note;
        private readonly Timer _settle = new Timer { Interval = 700 }; // a moving slider is applied once it rests
        private readonly List<Font> _fonts = new List<Font>();
        private readonly Dictionary<PowerMode, Target> _targets = PowerModes.All.ToDictionary(mode => mode, mode => new Target { Mode = mode }.Checked());
        private PowerMode _mode = PowerMode.Performance;
        private int[] _ladder;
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

            _fanText = AddLabel("", "Segoe UI", 9.5f, 14, 48, 344, 20, Color.White);
            _fan = AddSlider("Vitesse du ventilateur", 68, 1, FanTable.Levels, 1);
            _celsiusText = AddLabel("", "Segoe UI", 9.5f, 14, 106, 344, 20, Color.White);
            _celsius = AddSlider("Température maximale du processeur", 126, Target.MinCelsius, Target.MaxCelsius, 5);

            AddLabel("Limites appliquées", "Segoe UI Semibold", 9.5f, 14, 168, 344, 20, Color.White);
            for (int i = 0; i < _names.Length; i++)
            {
                _names[i] = AddLabel("", "Segoe UI", 9, 14, 190 + 21 * i, 84, 20, SwitchForm.Muted);
                _values[i] = AddLabel("", "Segoe UI", 9, 100, 190 + 21 * i, 266, 20, Color.White);
            }
            _note = AddLabel("", "Segoe UI", 8.5f, 14, 277, 344, 44, Color.FromArgb(255, 190, 110));

            _settle.Tick += (s, e) =>
            {
                _settle.Stop();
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

        private TrackBar AddSlider(string name, int y, int minimum, int maximum, int step)
        {
            var slider = new TrackBar
            {
                AutoSize = false, Bounds = Area(6, y, 358, 32), Minimum = minimum, Maximum = maximum, TickFrequency = step,
                SmallChange = 1, LargeChange = step, BackColor = SwitchForm.Card, AccessibleName = name,
            };
            slider.ValueChanged += (s, e) =>
            {
                if (_showing) return;
                _targets[_mode] = new Target { Mode = _mode, FanLevel = _fan.Value, Celsius = _celsius.Value };
                ShowTexts();
                _settle.Stop();
                _settle.Start();
            };
            Controls.Add(slider);
            return slider;
        }

        /// <summary>The values of the mode shown.</summary>
        public Target Target => _targets[_mode];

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
            _showing = true;
            _fan.Value = Target.FanLevel;
            _celsius.Value = Target.Celsius;
            _showing = false;
            ShowTexts();
        }

        private void ShowTexts()
        {
            _fanText.Text = "Ventilateur : " + (_ladder == null ? "niveau " + _fan.Value : SwitchForm.Rpm(_ladder[_fan.Value - 1]));
            _celsiusText.Text = "Processeur : " + _celsius.Value + " °C maximum";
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
            if (_ladder == null)
            {
                _ladder = status.FanLadder;
                ShowTexts();
            }
            var target = status.Target;
            var mode = target?.Target.Mode ?? status.Mode;
            if (mode != _mode && _targets.ContainsKey(mode))
            {
                ShowMode(mode);
                ShowSwitch(target != null);
            }
            // Right after a click, the reading may still be the one from before.
            if ((target != null) == _active || (DateTime.UtcNow - _asked).TotalSeconds > 4) ShowSwitch(target != null);
            _switch.Enabled = status.Error == null && (status.PluggedIn || target != null);

            if (target == null || target.Paused)
            {
                Show(0, "Aucune", "");
                for (int line = 1; line < _names.Length; line++) Show(line, "", "");
                _note.Text = target != null ? "En pause sur batterie. Reprend dès que le PC est branché." : status.PluggedIn ? "" : "Disponible sur secteur uniquement.";
                return;
            }
            Show(0, "Fréquence", (target.LimitMhz == 0 ? "aucune limite" : SwitchForm.Ghz(target.LimitMhz) + " maximum")
                + (target.Mhz.HasValue ? " (mesuré : " + SwitchForm.Ghz(target.Mhz.Value) + ")" : ""));
            Show(1, "À cause de", target.Constraint == Constraint.None ? "rien, le processeur est libre"
                : target.Constraint == Constraint.Fan ? "le ventilateur (" + target.Ceiling + " °C à ne pas dépasser)"
                : "la température (" + target.Target.Celsius + " °C)");
            Show(2, "Ventilateur", SwitchForm.Rpm(target.TargetRpm) + " minimum" + (status.Fan.HasValue ? " (mesuré : " + status.Fan.Value.ToString("N0", SwitchForm.French) + ")" : ""));
            Show(3, "Puissance", target.SustainedWatts.HasValue ? target.SustainedWatts + " W" + (target.BoostWatts.HasValue ? ", pointes à " + target.BoostWatts + " W" : "") : "limite d'usine");
            _note.Text = target.CannotHold ? "Impossible à tenir, même au minimum. La carte graphique chauffe sans doute trop : monte le ventilateur." : "";
        }

        private void Show(int line, string name, string value)
        {
            _names[line].Text = name;
            _values[line].Text = value;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _settle.Dispose();
                foreach (var font in _fonts) font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
