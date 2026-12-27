using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>The right part of the window in the "Auto" mode: the fan speed, the learning and what it has found.</summary>
    internal sealed class AutoPanel : Panel
    {
        private const int Lines = 5;
        private static readonly Color Warning = Color.FromArgb(255, 190, 110), Neutral = Color.FromArgb(75, 83, 105);

        private readonly float _scale;
        private readonly List<Font> _fonts = new List<Font>();
        private readonly TrackBar _fan;
        private readonly Label _fanValue, _help, _progressText, _game, _result, _now, _note;
        private readonly Button _learn;
        private readonly Panel _bar, _done;
        private readonly Label[] _effects = new Label[3], _correlations = new Label[3], _losses = new Label[3];
        private readonly Label[] _speeds = new Label[Lines], _fps = new Label[Lines];
        private readonly Label _effectsTitle, _offersTitle;
        private readonly Timer _settle = new Timer { Interval = 700 }; // a moving slider is applied once it rests
        private int[] _ladder;
        private bool _learning, _showing;
        private DateTime _asked;

        public event Action<int> Requested;
        public event Action<bool> LearnRequested;

        public AutoPanel(float scale)
        {
            _scale = scale;
            BackColor = SwitchForm.Card;
            DoubleBuffered = true;

            AddLabel("Auto", 12.5f, true, 14, 9, 230, 26);
            AddLabel("Ventilateur maximum", 9, false, 14, 46, 136, 20);
            _fan = new TrackBar
            {
                AutoSize = false, Bounds = Area(150, 42, 130, 28), Minimum = 1, Maximum = FanTable.Levels, Value = 4, LargeChange = 1,
                TickStyle = TickStyle.None, BackColor = SwitchForm.Card, AccessibleName = "Ventilateur maximum",
            };
            _fan.ValueChanged += (s, e) =>
            {
                ShowFan();
                if (_showing) return;
                _settle.Stop();
                _settle.Start();
            };
            Controls.Add(_fan);
            _fanValue = AddLabel("", 9, false, 280, 46, 88, 20);
            _settle.Tick += (s, e) =>
            {
                _settle.Stop();
                _asked = DateTime.UtcNow;
                Requested?.Invoke(FanLevel);
            };

            _help = AddLabel("1. Enlève V-Sync et la limite de FPS du jeu.\n2. Laisse le jeu sur une scène fixe.\n3. Clique sur Optimiser, puis reviens dans le jeu.", 9, false, 14, 78, 344, 56, SwitchForm.Muted);
            _learn = new Button { FlatStyle = FlatStyle.Flat, Bounds = Area(14, 140, 344, 34), Font = NewFont(10.5f, true), ForeColor = Color.White };
            _learn.FlatAppearance.BorderSize = 0;
            _learn.Click += (s, e) =>
            {
                _asked = DateTime.UtcNow;
                bool start = !_learning;
                ShowLearn(start);
                LearnRequested?.Invoke(start);
            };
            Controls.Add(_learn);
            _bar = new Panel { Bounds = Area(14, 184, 344, 8), BackColor = SwitchForm.Background };
            _done = new Panel { Bounds = new Rectangle(0, 0, 0, Px(8)), BackColor = PowerMode.Auto.Color() };
            _bar.Controls.Add(_done);
            Controls.Add(_bar);
            _progressText = AddLabel("", 9, false, 14, 196, 350, 38);

            _game = AddLabel("", 9, false, 14, 240, 344, 20, SwitchForm.Muted);
            _result = AddLabel("", 12.5f, true, 14, 258, 350, 26);

            _effectsTitle = AddLabel("Effet sur les FPS", 9.5f, true, 14, 294, 160, 20);
            for (int i = 0; i < _effects.Length; i++)
            {
                _effects[i] = AddLabel("", 9, false, 14, 316 + 21 * i, 142, 20, SwitchForm.Muted);
                _correlations[i] = AddLabel("", 9, false, 156, 316 + 21 * i, 106, 20);
                _losses[i] = AddLabel("", 9, false, 262, 316 + 21 * i, 106, 20);
            }
            _offersTitle = AddLabel("Selon le ventilateur", 9.5f, true, 14, 386, 344, 20);
            for (int i = 0; i < Lines; i++)
            {
                _speeds[i] = AddLabel("", 9, false, 14, 408 + 19 * i, 142, 19, SwitchForm.Muted);
                _fps[i] = AddLabel("", 9, false, 156, 408 + 19 * i, 200, 19);
            }
            _now = AddLabel("", 9, false, 14, 508, 350, 36);
            _note = AddLabel("", 8.5f, false, 14, 547, 350, 38, Warning);
            ShowLearn(false);
        }

        public int FanLevel => _fan.Value;

        public static string NameOf(Knob knob) =>
            knob == Knob.Power ? "Puissance en ECO" : knob == Knob.GpuClock ? "Carte graphique" : "Processeur";

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Rectangle Area(int x, int y, int width, int height) => new Rectangle(Px(x), Px(y), Px(width), Px(height));

        private Font NewFont(float points, bool strong)
        {
            var font = new Font(strong ? "Segoe UI Semibold" : "Segoe UI", points * _scale * 96 / 72, GraphicsUnit.Pixel);
            _fonts.Add(font);
            return font;
        }

        private Label AddLabel(string text, float points, bool strong, int x, int y, int width, int height, Color? color = null)
        {
            var label = new Label { Text = text, Bounds = Area(x, y, width, height), Font = NewFont(points, strong), ForeColor = color ?? Color.White, UseMnemonic = false };
            Controls.Add(label);
            return label;
        }

        private void ShowFan() => _fanValue.Text = _ladder == null ? "niveau " + _fan.Value : SwitchForm.Rpm(_ladder[_fan.Value - 1]);

        private void ShowLearn(bool learning)
        {
            _learning = learning;
            SetText(_learn, learning ? "Arrêter" : "Optimiser");
            _learn.BackColor = learning ? Neutral : PowerMode.Auto.Color();
        }

        private static string Fps(double value) => Math.Round(value) + " FPS";

        public void ShowStatus(Status status)
        {
            if (_ladder == null && status.FanLadder != null)
            {
                _ladder = status.FanLadder;
                ShowFan();
            }
            bool fresh = (DateTime.UtcNow - _asked).TotalSeconds < 4; // the reading may still be the one from before a click
            if (!fresh && !_settle.Enabled && status.AutoFan > 0 && _fan.Value != status.AutoFan)
            {
                _showing = true;
                _fan.Value = status.AutoFan;
                _showing = false;
            }
            var auto = status.Auto;
            if (auto == null) return;
            if (auto.Learning == _learning || !fresh) ShowLearn(auto.Learning);
            _learn.Enabled = !auto.Paused;

            _bar.Visible = auto.Learning;
            _done.Width = (int)(_bar.Width * auto.Progress);
            SetText(_progressText, !auto.Learning ? "" : (auto.WaitsForGame ? "En attente : mets le jeu au premier plan." : auto.Step)
                + (auto.SecondsLeft == 0 ? "" : "\n" + Math.Round(100 * auto.Progress) + " %, encore " + (auto.SecondsLeft < 90 ? "1 min" : Math.Round(auto.SecondsLeft / 60.0) + " min") + " environ"));

            SetText(_game, auto.Game == null ? "Aucun jeu au premier plan" : auto.Known ? auto.Game + ", réglages enregistrés" : auto.Game + ", pas encore appris");
            SetText(_result, auto.Best == null ? "" : Fps(auto.Best.Fps) + " à " + SwitchForm.Rpm(auto.Best.Fan)
                + (auto.Precision.HasValue ? " (± " + Math.Max(1, Math.Round(auto.Precision.Value)) + " FPS)" : ""));

            _effectsTitle.Visible = auto.Effects.Length > 0;
            for (int i = 0; i < _effects.Length; i++)
            {
                var effect = i < auto.Effects.Length ? auto.Effects[i] : null;
                SetText(_effects[i], effect == null ? "" : NameOf(effect.Knob));
                SetText(_correlations[i], effect == null ? "" : "corrélation " + effect.Correlation.ToString("0.00", SwitchForm.French));
                SetText(_losses[i], effect == null ? "" : effect.Fps < 0.5 ? "aucun effet" : "jusqu'à " + Fps(effect.Fps));
            }
            _offersTitle.Visible = auto.Offers.Length > 0;
            var offers = auto.Offers.Skip(Math.Max(0, auto.Offers.Length - Lines)).ToArray();
            for (int i = 0; i < Lines; i++)
            {
                SetText(_speeds[i], i < offers.Length ? SwitchForm.Rpm(offers[i].Key) : "");
                SetText(_fps[i], i < offers.Length ? Fps(offers[i].Value) : "");
            }

            var setup = auto.Setup;
            SetText(_now, auto.Paused ? "" : "En ce moment : " + (auto.Fps >= 1 ? Fps(auto.Fps) + ", " : "") + "mode " + setup.Base.Name() + (auto.EcoRaised ? " renforcé à " + Math.Round(100 * setup.Power) + " %" : "")
                + "\nCarte graphique " + (setup.GpuMhz == 0 ? "libre" : setup.GpuMhz + " MHz max") + ", processeur " + (setup.CpuMhz == 0 ? "libre" : SwitchForm.Ghz(setup.CpuMhz) + " max"));
            SetText(_note, auto.Paused ? "En pause sur batterie. Reprend dès que le PC est branché." : auto.Message
                ?? (auto.Known && auto.Best != null && !auto.Precision.HasValue && !auto.Learning ? "Pas encore essayé avec ce ventilateur. Clique sur Optimiser." : ""));
        }

        private static void SetText(Control control, string text)
        {
            if (control.Text != text) control.Text = text;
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
