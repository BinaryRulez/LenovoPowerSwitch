using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>The right part of the window in "ECO Test": the button, the progress and the text to copy.</summary>
    internal sealed class EcoTestPanel : Panel
    {
        private static readonly Color Neutral = Color.FromArgb(75, 83, 105);

        private readonly float _scale;
        private readonly List<Font> _fonts = new List<Font>();
        private readonly Button _power, _limit, _copy;
        private readonly Panel _bar, _done;
        private readonly Label _progress;
        private readonly TextBox _report;
        private EcoTestPart _running;
        private DateTime _asked;

        /// <summary>None to stop.</summary>
        public event Action<EcoTestPart> RunRequested;

        public EcoTestPanel(float scale)
        {
            _scale = scale;
            BackColor = SwitchForm.Card;
            DoubleBuffered = true;

            AddLabel("ECO Test", 12.5f, true, 9, 26, Color.White);
            AddLabel("Dans le jeu : V-Sync et limite de FPS désactivés, scène fixe.\nClique sur un test, reviens tout de suite dans le jeu et n'y touche plus.\nUne notification annonce la fin.", 9, false, 40, 58, SwitchForm.Muted);
            _power = AddButton("", 104);
            _power.Click += (s, e) => Ask(EcoTestPart.Power);
            _limit = AddButton("", 146);
            _limit.Click += (s, e) => Ask(EcoTestPart.FpsLimit);
            _bar = new Panel { Bounds = Area(14, 194, 344, 8), BackColor = SwitchForm.Background };
            _done = new Panel { Bounds = new Rectangle(0, 0, 0, Px(8)), BackColor = PowerMode.EcoTest.Color() };
            _bar.Controls.Add(_done);
            Controls.Add(_bar);
            _progress = AddLabel("", 9, false, 208, 58, Color.White);
            _report = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = SwitchForm.Background, ForeColor = Color.White,
                Bounds = Area(14, 192, 344, 342), Font = NewFont(8.5f, false), Visible = false, AccessibleName = "Résultat du test",
            };
            Controls.Add(_report);
            _copy = AddButton("Copier le résultat", 544);
            _copy.Visible = false;
            _copy.BackColor = PowerMode.EcoTest.Color();
            _copy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(_report.Text);
                    _copy.Text = "Copié. Colle-le dans la conversation";
                }
                catch (ExternalException) { _copy.Text = "Presse-papiers occupé, réessaie"; }
            };
            ShowRun(EcoTestPart.None);
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Rectangle Area(int x, int y, int width, int height) => new Rectangle(Px(x), Px(y), Px(width), Px(height));

        private Font NewFont(float points, bool strong)
        {
            var font = new Font(strong ? "Segoe UI Semibold" : "Segoe UI", points * _scale * 96 / 72, GraphicsUnit.Pixel);
            _fonts.Add(font);
            return font;
        }

        private Label AddLabel(string text, float points, bool strong, int y, int height, Color color)
        {
            var label = new Label { Text = text, Bounds = Area(14, y, 350, height), Font = NewFont(points, strong), ForeColor = color, UseMnemonic = false };
            Controls.Add(label);
            return label;
        }

        private Button AddButton(string text, int y)
        {
            var button = new Button { Text = text, FlatStyle = FlatStyle.Flat, Bounds = Area(14, y, 344, 34), Font = NewFont(9.5f, true), ForeColor = Color.White };
            button.FlatAppearance.BorderSize = 0;
            Controls.Add(button);
            return button;
        }

        private void Ask(EcoTestPart part)
        {
            _asked = DateTime.UtcNow;
            part = _running == EcoTestPart.None ? part : EcoTestPart.None;
            ShowRun(part);
            RunRequested?.Invoke(part);
        }

        private void ShowRun(EcoTestPart running)
        {
            _running = running;
            bool idle = running == EcoTestPart.None;
            SetText(_power, idle ? "1. Puissance : graphismes au plus haut (25 min)" : "Arrêter le test");
            SetText(_limit, "2. Limiteur 60 FPS : graphismes bas (5 min)");
            _limit.Visible = idle;
            _power.BackColor = idle ? PowerMode.EcoTest.Color() : Neutral;
            _limit.BackColor = PowerMode.EcoTest.Color();
        }

        public void ShowStatus(Status status)
        {
            var test = status.EcoTest;
            if (test == null) return;
            bool running = test.Running != EcoTestPart.None;
            // Right after a click, the reading may still be the one from before.
            if (test.Running != _running && (DateTime.UtcNow - _asked).TotalSeconds < 4) return;
            if (_report.Text != (test.Report ?? ""))
            {
                _report.Text = test.Report ?? "";
                _copy.Text = "Copier le résultat";
            }
            ShowRun(test.Running);
            _power.Enabled = _limit.Enabled = status.PluggedIn || running;
            _report.Visible = _copy.Visible = !running && test.Report != null;
            _bar.Visible = _progress.Visible = running;
            _done.Width = (int)(_bar.Width * test.Progress);
            SetText(_progress, (test.WaitsForGame ? "En attente : mets le jeu au premier plan." : test.Step)
                + "\n" + Math.Round(100 * test.Progress) + " %, encore " + Math.Max(1, Math.Round(test.SecondsLeft / 60.0)) + " min au plus" + (test.Fps >= 1 ? ", " + Math.Round(test.Fps) + " FPS" : ""));
        }

        private static void SetText(Control control, string text)
        {
            if (control.Text != text) control.Text = text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var font in _fonts) font.Dispose();
            base.Dispose(disposing);
        }
    }
}
