using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>A check box drawn as a switch.</summary>
    internal sealed class ToggleSwitch : CheckBox
    {
        public ToggleSwitch() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float gap = Height / 8f, knob = Height - 1 - 2 * gap;
            using (var path = LetterIcon.RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), (Height - 2) / 2f))
            using (var brush = new SolidBrush(Checked && Enabled ? PowerMode.Eco.Color() : TargetPanel.Neutral))
            {
                g.FillPath(brush, path);
                if (Focused && ShowFocusCues) using (var pen = new Pen(Color.White, gap / 2)) g.DrawPath(pen, path);
            }
            using (var brush = new SolidBrush(Enabled ? Color.White : SwitchForm.Muted)) g.FillEllipse(brush, Checked ? Width - 1 - gap - knob : gap, gap, knob, knob);
        }
    }

    /// <summary>The highest FPS for every game: a switch and a number.</summary>
    internal sealed class LimitPanel : Panel
    {
        private readonly ToggleSwitch _on;
        private readonly NumericUpDown _fps;
        private readonly Label _note;
        private readonly Font _strong, _normal;
        private readonly ToolTip _help = new ToolTip { AutoPopDelay = 15000 };
        private readonly Timer _settle = new Timer { Interval = 1200 }; // a number being typed is applied once it is complete
        private bool _showing, _failed;
        private DateTime _asked;

        public event Action<bool, int> Requested;

        public LimitPanel(float scale)
        {
            int Px(float value) => (int)Math.Round(value * scale);
            Font NewFont(string family, float points) => new Font(family, points * scale * 96 / 72, GraphicsUnit.Pixel);
            BackColor = SwitchForm.Card;
            _strong = NewFont("Segoe UI Semibold", 11);
            _normal = NewFont("Segoe UI", 9);
            _on = new ToggleSwitch { AccessibleName = "Limite de FPS", Bounds = new Rectangle(Px(14), Px(12), Px(46), Px(24)), Enabled = false, Cursor = Cursors.Hand };
            var name = new Label { Text = "Limite de FPS", Font = _strong, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(Px(68), Px(11), Px(150), Px(26)) };
            _fps = new NumericUpDown
            {
                AccessibleName = "Nombre de FPS", Minimum = FpsLimiter.Lowest, Maximum = FpsLimiter.Highest, Value = 60, Font = _strong, TextAlign = HorizontalAlignment.Center,
                BackColor = SwitchForm.Background, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(Px(244), Px(10), Px(78), Px(28)), Enabled = false,
            };
            _note = new Label { Font = _normal, ForeColor = SwitchForm.Muted, UseMnemonic = false, Bounds = new Rectangle(Px(14), Px(45), Px(312), Px(20)) };
            Controls.AddRange(new Control[] { _on, name, _fps, _note });
            _help.SetToolTip(_note, "Pour tous les jeux, dans tous les modes, même en cours de partie. C'est RTSS, le limiteur de MSI Afterburner, qui l'applique : il doit rester ouvert.");
            _note.Click += (s, e) =>
            {
                // Through Explorer, so that the browser does not start with administrator rights.
                if (_failed) Process.Start("explorer.exe", RtssFrameLimit.Site)?.Dispose();
            };
            _on.CheckedChanged += (s, e) => { if (!_showing) Ask(); };
            // A click selects the number: the next digits replace it.
            _fps.Enter += (s, e) => BeginInvoke((Action)(() => _fps.Select(0, _fps.Text.Length)));
            _fps.TextChanged += (s, e) =>
            {
                if (_showing) return;
                _settle.Stop();
                _settle.Start();
            };
            _fps.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true; // no sound
                Ask();
            };
            _settle.Tick += (s, e) => Ask();
        }

        private void Ask()
        {
            _asked = DateTime.UtcNow;
            _showing = true;
            int fps = (int)_fps.Value; // also reads what is typed
            _showing = false;
            _settle.Stop();
            Requested?.Invoke(_on.Checked, fps);
        }

        public void ShowStatus(Status status)
        {
            var limit = status.Limit;
            bool learning = status.Target?.Learning == true;
            _on.Enabled = _fps.Enabled = !learning;
            if (_settle.Enabled || (DateTime.UtcNow - _asked).TotalSeconds < 3) return; // the status may still be the one from before a click
            _showing = true;
            _on.Checked = limit.On;
            if (_fps.Value != limit.Fps) _fps.Value = limit.Fps;
            _showing = false;
            _failed = limit.State == LimitState.Failed;
            _note.Cursor = _failed ? Cursors.Hand : Cursors.Default;
            bool installing = limit.State == LimitState.Installing, waiting = limit.State == LimitState.Waiting, warning = _failed || limit.On && !installing && limit.State > LimitState.Held;
            string text = installing ? "Installation de RTSS en cours, une minute environ…"
                : waiting ? "Le site de RTSS est en panne : je réessaie tout seul."
                : _failed ? "Échec. Clique ici pour installer RTSS à la main."
                : !limit.Available ? "La première fois, RTSS s'installe tout seul."
                : !limit.On ? "Sans limite."
                : learning ? "Suspendue pendant « Optimiser »."
                : limit.State == LimitState.Closed ? "RTSS est fermé : éteins puis rallume la limite."
                : limit.State == LimitState.Ignored ? "RTSS n'agit pas sur ce jeu : relance-le."
                : limit.State == LimitState.Held ? "OK, le jeu la respecte." : "Pour tous les jeux.";
            if (_note.Text != text) _note.Text = text;
            _note.ForeColor = warning ? Color.FromArgb(255, 190, 110) : SwitchForm.Muted;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _settle.Dispose();
                _help.Dispose();
            }
            base.Dispose(disposing);
            if (!disposing) return;
            _strong.Dispose();
            _normal.Dispose();
        }
    }
}
