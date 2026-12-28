using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>At the far right of the window: every result of "Optimiser", which can be named, used again, kept at the top or removed.</summary>
    internal sealed class HistoryPanel : Panel
    {
        private const int CardHeight = 112, Gap = 8;

        private static readonly Color Gold = Color.FromArgb(235, 180, 60), Danger = Color.FromArgb(190, 50, 50);

        private sealed class Card
        {
            public DateTime Date;
            public bool Favourite;
            public Button Use;
        }

        private readonly float _scale;
        private readonly Font _title, _strong, _normal;
        private readonly Label _empty;
        private readonly CheckBox _only;
        private Status _status;
        private readonly Panel _list;
        private readonly ToolTip _help = new ToolTip { AutoPopDelay = 15000 };
        private readonly List<Card> _cards = new List<Card>();
        private DateTime? _used, _asked; // the result in use, and the one that a click has just asked for (null for none)
        private DateTime _askedAt;

        public event Action<DateTime> UseRequested;
        public event Action UnmarkRequested;
        public event Action<Action<History>> Changed;
        public event Action<bool> OnlyRunningChanged;

        public HistoryPanel(float scale, Size size)
        {
            _scale = scale;
            Size = size;
            BackColor = SwitchForm.Card;
            _title = NewFont("Segoe UI Semibold", 12.5f);
            _strong = NewFont("Segoe UI Semibold", 10);
            _normal = NewFont("Segoe UI", 9);
            Controls.Add(new Label { Text = "Historique", Font = _title, ForeColor = Color.White, Bounds = new Rectangle(Px(14), Px(9), Px(106), Px(26)) });
            _only = new CheckBox { Text = "Seulement le jeu en cours", Font = _normal, ForeColor = Color.White, UseMnemonic = false, Bounds = new Rectangle(Px(124), Px(12), Width - Px(130), Px(22)) };
            _help.SetToolTip(_only, "Masque les optimisations des autres jeux. Sans jeu ouvert, tout s'affiche.");
            _only.CheckedChanged += (s, e) =>
            {
                OnlyRunningChanged?.Invoke(_only.Checked);
                if (_status != null) ShowStatus(_status);
            };
            Controls.Add(_only);
            _empty = new Label
            {
                Font = _normal, ForeColor = SwitchForm.Muted,
                Bounds = new Rectangle(Px(14), Px(46), Width - Px(28), Px(60)),
            };
            Controls.Add(_empty);
            _list = new Panel { AutoScroll = true, Bounds = new Rectangle(Px(10), Px(42), Width - Px(14), Height - Px(50)) };
            Controls.Add(_list);
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Font NewFont(string family, float points) => new Font(family, points * _scale * 96 / 72, GraphicsUnit.Pixel);

        public void SetOnlyRunning(bool only) => _only.Checked = only;

        public void ShowStatus(Status status)
        {
            _status = status;
            var entries = _only.Checked ? History.Only(status.History, status.Running) : status.History;
            // The names are not read again: this panel is the only one that changes them, and one may be being typed.
            if (!entries.Select(e => (e.Date, e.Favourite)).SequenceEqual(_cards.Select(c => (c.Date, c.Favourite)))) Fill(entries, status.FanLadder);
            _empty.Visible = entries.Length == 0;
            _empty.Text = status.History.Length == 0 ? "Rien pour l'instant.\nChaque résultat d'« Optimiser » arrivera ici." : "Rien pour ce jeu. Les autres jeux sont masqués.";
            var target = status.Target;
            _used = target?.Learning == true ? null : target?.InUse?.Date;
            if ((DateTime.UtcNow - _askedAt).TotalSeconds < 3) _used = _asked; // the reading may still be the one from before the click
            for (int i = 0; i < entries.Length; i++)
                ShowUse(_cards[i].Use, _used == entries[i].Date, status.PluggedIn && target?.Learning != true);
        }

        private static void ShowUse(Button button, bool used, bool possible)
        {
            string text = used ? "En marche" : "Remettre en marche";
            if (button.Text != text) button.Text = text;
            button.BackColor = used ? PowerMode.Custom.Color() : TargetPanel.Neutral;
            button.Enabled = possible || used;
        }

        private void Fill(HistoryEntry[] entries, int[] ladder)
        {
            int scrolled = -_list.AutoScrollPosition.Y;
            _list.SuspendLayout();
            foreach (Control old in _list.Controls.Cast<Control>().ToArray()) old.Dispose();
            _cards.Clear();
            _list.AutoScrollPosition = Point.Empty;
            int width = _list.Width - SystemInformation.VerticalScrollBarWidth - Px(4);
            foreach (var entry in entries)
            {
                var date = entry.Date;
                var card = new Panel { BackColor = SwitchForm.CardHover, Bounds = new Rectangle(0, _cards.Count * Px(CardHeight + Gap), width, Px(CardHeight)) };
                if (entry.Favourite)
                    card.Paint += (s, e) => { using (var pen = new Pen(Gold, 2 * Px(2))) e.Graphics.DrawRectangle(pen, 0, 0, card.Width, card.Height); }; // half of it is outside
                int right = Px(92), left = width - right - Px(20);
                var name = new TextBox
                {
                    Text = entry.Name, MaxLength = 40, Font = _strong, ForeColor = Color.White, BackColor = SwitchForm.Card, BorderStyle = BorderStyle.FixedSingle,
                    Bounds = new Rectangle(Px(8), Px(7), left, Px(24)), AccessibleName = "Nom",
                };
                var hint = new Label { Text = "Donner un nom", Font = _normal, ForeColor = SwitchForm.Muted, Dock = DockStyle.Fill, Cursor = Cursors.IBeam, Visible = entry.Name == "" };
                hint.Click += (s, e) => name.Focus();
                name.Controls.Add(hint);
                name.Enter += (s, e) => hint.Visible = false;
                string saved = entry.Name;
                void Save()
                {
                    if (name.Text.Trim() == saved) return;
                    saved = name.Text.Trim();
                    string text = saved;
                    Changed?.Invoke(history => history.Rename(date, text));
                }
                name.Leave += (s, e) =>
                {
                    Save();
                    hint.Visible = saved == "";
                };
                name.KeyDown += (s, e) =>
                {
                    if (e.KeyCode != Keys.Enter) return;
                    e.SuppressKeyPress = true;
                    Save();
                };
                _help.SetToolTip(name, "Écris un nom, puis Entrée");
                card.Controls.Add(name);
                string game = entry.Game.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? entry.Game.Substring(0, entry.Game.Length - 4) : entry.Game;
                AddLabel(card, game + ", " + entry.Date.ToLocalTime().ToString("d MMM HH:mm", SwitchForm.French), _normal, SwitchForm.Muted, new Rectangle(Px(8), Px(36), left, Px(20)), ContentAlignment.TopLeft);
                AddLabel(card, Math.Round(entry.Result.Fps) + " FPS", _strong, Color.White, new Rectangle(width - right - Px(8), Px(9), right, Px(22)), ContentAlignment.TopRight);
                AddLabel(card, SwitchForm.Rpm(ladder[entry.Goal.Level - 1]), _normal, Color.White, new Rectangle(width - right - Px(8), Px(36), right, Px(20)), ContentAlignment.TopRight);
                AddLabel(card, "CPU " + Math.Round(entry.Result.Cpu) + " °C, GPU " + Math.Round(entry.Result.Gpu) + " °C", _normal, SwitchForm.Muted, new Rectangle(Px(8), Px(56), left, Px(20)), ContentAlignment.TopLeft);
                if (entry.Goal.Most > 0) AddLabel(card, "max " + entry.Goal.Most + " °C", _normal, Color.White, new Rectangle(width - right - Px(8), Px(56), right, Px(20)), ContentAlignment.TopRight);
                int small = Px(32), across = width - Px(16) - 2 * (small + Px(6));
                var use = AddButton(card, "", null, "Reprend ces réglages, ce ventilateur et cette température. Reste en marche tant que tu ne changes ni réglage ni mode. Un second clic enlève la marque sans rien changer.", Px(8), across, _normal);
                bool favourite = entry.Favourite;
                var star = AddButton(card, "", "Favori", favourite ? "Enlever des favoris" : "Mettre en favori : reste en haut de la liste", use.Right + Px(6), small, _normal);
                star.Paint += (s, e) => DrawStar(e.Graphics, star.ClientSize, favourite);
                star.Click += (s, e) => Changed?.Invoke(history => history.Favour(date, !favourite));
                var remove = AddButton(card, "", "Supprimer", "Supprimer de l'historique. Le réglage en cours ne change pas.", star.Right + Px(6), small, _normal);
                ConfirmRemoval(remove, star, use, date);
                use.Click += (s, e) =>
                {
                    _asked = _used == date ? (DateTime?)null : date;
                    _used = _asked;
                    _askedAt = DateTime.UtcNow;
                    foreach (var other in _cards) ShowUse(other.Use, other.Date == _used, true);
                    if (_used == null) UnmarkRequested?.Invoke();
                    else UseRequested?.Invoke(date);
                };
                _list.Controls.Add(card);
                _cards.Add(new Card { Date = date, Favourite = favourite, Use = use });
            }
            _list.ResumeLayout();
            _list.AutoScrollPosition = new Point(0, scrolled);
        }

        private Button AddButton(Panel card, string text, string name, string help, int x, int width, Font font)
        {
            var button = new Button { Text = text, AccessibleName = name, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = TargetPanel.Neutral, Font = font, Bounds = new Rectangle(x, Px(80), width, Px(25)) };
            button.FlatAppearance.BorderSize = 0;
            _help.SetToolTip(button, help);
            card.Controls.Add(button);
            return button;
        }

        private void DrawStar(Graphics g, Size size, bool full)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var points = Enumerable.Range(0, 10).Select(i =>
            {
                double angle = i * Math.PI / 5, radius = Px(8) * (i % 2 == 0 ? 1 : 0.42);
                return new PointF((float)(size.Width / 2.0 + radius * Math.Sin(angle)), (float)(size.Height / 2.0 + Px(1) - radius * Math.Cos(angle)));
            }).ToArray();
            if (full) using (var brush = new SolidBrush(Gold)) g.FillPolygon(brush, points);
            else using (var pen = new Pen(Color.White, 1.3f * _scale)) g.DrawPolygon(pen, points);
        }

        private void DrawCross(Graphics g, Size size)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = size.Width / 2f, y = size.Height / 2f, arm = 4.5f * _scale;
            using (var pen = new Pen(Color.White, 1.6f * _scale))
            {
                g.DrawLine(pen, x - arm, y - arm, x + arm, y + arm);
                g.DrawLine(pen, x - arm, y + arm, x + arm, y - arm);
            }
        }

        /// <summary>A second click is needed within a few seconds: a removed result cannot come back.</summary>
        private void ConfirmRemoval(Button button, Button star, Button use, DateTime date)
        {
            var timer = new Timer { Interval = 4000 };
            Rectangle small = button.Bounds;
            bool sure = false;
            void Ask(bool ask)
            {
                sure = ask;
                star.Visible = use.Visible = !ask;
                button.Bounds = ask ? new Rectangle(use.Left, use.Top, small.Right - use.Left, small.Height) : small;
                button.Text = ask ? "Supprimer ? Clique encore pour confirmer" : "";
                button.BackColor = ask ? Danger : TargetPanel.Neutral;
                timer.Enabled = ask;
            }
            timer.Tick += (s, e) => Ask(false);
            button.Leave += (s, e) => { if (sure) Ask(false); };
            button.Disposed += (s, e) => timer.Dispose();
            button.Paint += (s, e) => { if (!sure) DrawCross(e.Graphics, button.ClientSize); };
            button.Click += (s, e) =>
            {
                if (sure) Changed?.Invoke(history => history.Remove(date));
                Ask(!sure);
            };
        }

        private static void AddLabel(Panel card, string text, Font font, Color color, Rectangle bounds, ContentAlignment align) =>
            card.Controls.Add(new Label { Text = text, Font = font, ForeColor = color, Bounds = bounds, TextAlign = align, AutoEllipsis = true, UseMnemonic = false });

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            _help.Dispose();
            _title.Dispose();
            _strong.Dispose();
            _normal.Dispose();
        }
    }
}
