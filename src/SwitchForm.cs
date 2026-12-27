using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>One of the modes: a wide button, coloured when active.</summary>
    internal sealed class ModeButton : Button
    {
        private readonly float _scale;
        private bool _active, _hover;
        private string _detail;

        public PowerMode Mode { get; }

        public ModeButton(PowerMode mode, float scale)
        {
            Mode = mode;
            _scale = scale;
            Text = AccessibleName = mode.Name();
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value) return;
                _active = value;
                AccessibleDescription = value ? "Mode actif" : "";
                Invalidate();
            }
        }

        /// <summary>Replaces the description of the mode; null for the usual one.</summary>
        public string Detail
        {
            get => _detail;
            set
            {
                if (_detail == value) return;
                _detail = value;
                Invalidate();
            }
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color back = _active ? Mode.Color() : _hover && Enabled ? SwitchForm.CardHover : SwitchForm.Card;
            using (var path = LetterIcon.RoundedRectangle(new RectangleF(1, 1, Width - 3, Height - 3), Px(8)))
            using (var brush = new SolidBrush(back))
            {
                g.FillPath(brush, path);
                if (Focused && ShowFocusCues) using (var pen = new Pen(Color.White, Px(2))) g.DrawPath(pen, path);
            }

            int icon = Px(34), margin = Px(14);
            var iconArea = new Rectangle(margin, (Height - icon) / 2, icon, icon);
            LetterIcon.Draw(g, iconArea, Enabled ? _active ? ControlPaint.Dark(Mode.Color(), 0.05f) : Mode.Color() : PowerMode.Unknown.Color());

            int left = iconArea.Right + margin, width = Width - left - margin;
            Color title = Enabled ? Color.White : SwitchForm.Muted, detail = _active ? Color.White : SwitchForm.Muted;
            string description = Detail ?? (Enabled || Mode != PowerMode.Performance && !Mode.IsOwn() ? Mode.Description() : "Disponible sur secteur uniquement");
            using (var bold = new Font("Segoe UI Semibold", 12.5f * _scale * 96 / 72, GraphicsUnit.Pixel))
            using (var normal = new Font("Segoe UI", 9 * _scale * 96 / 72, GraphicsUnit.Pixel))
            {
                const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(g, _active ? Text + " (actif)" : Text, bold, new Rectangle(left, Height / 2 - Px(24), width, Px(26)), title, Flags);
                TextRenderer.DrawText(g, description, normal, new Rectangle(left, Height / 2 + Px(3), width, Px(20)), detail, Flags);
            }
        }
    }

    internal sealed class SwitchForm : Form
    {
        public static readonly Color Background = Color.FromArgb(24, 27, 36), Card = Color.FromArgb(38, 43, 56),
            CardHover = Color.FromArgb(52, 58, 75), Muted = Color.FromArgb(170, 176, 190);

        private readonly List<ModeButton> _buttons = new List<ModeButton>();
        private readonly Label _cpu, _gpu, _fan, _message;
        private readonly List<Control> _readings = new List<Control>();
        private readonly TargetPanel _panel;
        private readonly AutoPanel _auto;
        private readonly float _scale;
        private bool _wide;

        public event Action<PowerMode> ModeRequested;
        public event Action<Target> TargetRequested;

        public event Action<int> AutoRequested;
        public event Action<bool> LearnRequested;

        /// <summary>The fan speed shown for the "Auto" mode, active or not.</summary>
        public int AutoFan => _auto.FanLevel;

        /// <summary>The values shown in the panel for the current mode, active or not.</summary>
        public Target Target => _panel.Target;

        public Target TargetOf(PowerMode mode) => _panel.TargetOf(mode);

        public void SetTargets(IEnumerable<Target> targets) => _panel.SetTargets(targets);

        public SwitchForm(float scale)
        {
            _scale = scale;
            Text = "LenovoPowerSwitch";
            AutoScaleMode = AutoScaleMode.None; // sizes are scaled by hand
            BackColor = Background;
            ForeColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(Px(360), Px(350));

            int y = Px(12);
            foreach (var mode in PowerModes.Choices)
            {
                var button = new ModeButton(mode, scale) { Bounds = new Rectangle(Px(12), y, Px(336), Px(66)), Visible = !mode.IsOwn() };
                button.Click += (s, e) => ModeRequested?.Invoke(mode);
                _buttons.Add(button);
                Controls.Add(button);
                if (!mode.IsOwn()) y += Px(74); // the others come with the panel
            }

            int below = Controls.Count;
            _cpu = AddReading("Processeur", 0, y);
            _gpu = AddReading("Carte graphique", 1, y);
            _fan = AddReading("Ventilateur", 2, y);
            _message = AddLabel("", 8.5f, new Rectangle(Px(12), y + Px(68), Px(336), Px(34)), Color.FromArgb(255, 190, 110));

            for (int i = below; i < Controls.Count; i++) _readings.Add(Controls[i]);

            _panel = new TargetPanel(scale) { Bounds = new Rectangle(Px(360), Px(12), Px(PanelWidth), Px(PanelHeight)), Visible = false };
            _panel.Requested += target => TargetRequested?.Invoke(target);
            _panel.StopRequested += () => ModeRequested?.Invoke(_panel.Target.PowerSource);
            Controls.Add(_panel);
            _auto = new AutoPanel(scale) { Bounds = _panel.Bounds, Visible = false };
            _auto.Requested += fan => AutoRequested?.Invoke(fan);
            _auto.LearnRequested += start => LearnRequested?.Invoke(start);
            Controls.Add(_auto);
        }

        private const int PanelWidth = 372, PanelHeight = 590;

        private Label AddReading(string title, int column, int y)
        {
            int left = Px(12 + 112 * column);
            AddLabel(title, 9, new Rectangle(left, y + Px(4), Px(112), Px(20)), Muted);
            return AddLabel("…", 16, new Rectangle(left, y + Px(24), Px(112), Px(42)), Color.White);
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Label AddLabel(string text, float points, Rectangle bounds, Color color)
        {
            var label = new Label
            {
                Text = text, Bounds = bounds, ForeColor = color, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Font = new Font("Segoe UI", points * _scale * 96 / 72, GraphicsUnit.Pixel),
            };
            Controls.Add(label);
            return label;
        }

        public static string Degrees(int? value) => value.HasValue ? value + " °C" : "—";

        public static string Rpm(int value) => value.ToString("N0", French) + " tr/min";

        public static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

        public static string Ghz(double mhz) => (mhz / 1000).ToString("0.0", French) + " GHz";

        public static string Describe(Target target, int[] ladder) => Rpm(ladder[target.FanLevel - 1]) + ", " + target.Celsius + " °C max";

        public void ShowStatus(Status status)
        {
            bool custom = status.Target != null && !status.Target.Paused;
            foreach (var button in _buttons)
            {
                bool onMains = button.Mode == PowerMode.Performance || button.Mode.IsOwn();
                button.Active = button.Mode == status.ShownMode;
                button.Enabled = status.Error == null && (!onMains || status.PluggedIn);
                button.Detail = custom && button.Active ? (button.Mode == PowerMode.Custom ? "" : "Sur mesure : ") + Describe(status.Target.Target, status.FanLadder) : null;
            }
            _cpu.Text = Degrees(status.Cpu);
            _gpu.Text = Degrees(status.Gpu);
            _fan.Text = status.Fan.HasValue ? status.Fan.Value.ToString("N0", French) : "—";
            _message.Text = status.Error
                ?? (status.ShownMode == PowerMode.Unknown || status.ShownMode == PowerMode.Extreme ? "Mode actuel : " + status.ModeName : "");
            if (status.FanLadder != null && !_wide)
            {
                _wide = true;
                int right = Right, bottom = Bottom;
                ClientSize = new Size(Px(360 + PanelWidth + 12), Px(PanelHeight + 24));
                if (Visible) Location = new Point(Math.Max(0, right - Width), Math.Max(0, bottom - Height));
                for (int i = 0; i < _buttons.Count; i++) _buttons[i].Bounds = new Rectangle(Px(12), Px(12 + 93 * i), Px(336), Px(84));
                foreach (var button in _buttons) button.Visible = true;
                foreach (var reading in _readings) reading.Top += Px(480) - Px(12) - 3 * Px(74);
            }
            if (!_wide) return;
            _auto.Visible = status.Auto != null;
            _panel.Visible = status.Auto == null;
            if (status.Auto == null) _panel.ShowStatus(status);
            _auto.ShowStatus(status);
        }

        /// <summary>Shows the window above the notification area.</summary>
        public void BringUp()
        {
            if (!Visible)
            {
                var area = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(area.Right - Width - Px(12), area.Bottom - Height - Px(12));
                Show();
            }
            WindowState = FormWindowState.Normal;
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            const int UseImmersiveDarkMode = 20;
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, UseImmersiveDarkMode, ref on, sizeof(int)); }
            catch (DllNotFoundException) { } // only the colour of the title bar
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; // the program stays in the notification area
                Hide();
            }
            base.OnFormClosing(e);
        }
    }
}
