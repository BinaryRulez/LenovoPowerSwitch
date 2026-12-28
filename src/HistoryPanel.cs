using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>At the far right of the window: every result of "Optimiser", which can be named and used again.</summary>
    internal sealed class HistoryPanel : Panel
    {
        private const int CardHeight = 112, Gap = 8;

        private sealed class Card
        {
            public DateTime Date;
            public Button Use;
        }

        private readonly float _scale;
        private readonly Font _title, _strong, _normal;
        private readonly Label _empty;
        private readonly Panel _list;
        private readonly ToolTip _help = new ToolTip { AutoPopDelay = 15000 };
        private readonly List<Card> _cards = new List<Card>();
        private DateTime? _asked;
        private DateTime _askedAt;

        public event Action<DateTime> UseRequested;
        public event Action<DateTime, string> Renamed;

        public HistoryPanel(float scale, Size size)
        {
            _scale = scale;
            Size = size;
            BackColor = SwitchForm.Card;
            _title = NewFont("Segoe UI Semibold", 12.5f);
            _strong = NewFont("Segoe UI Semibold", 10);
            _normal = NewFont("Segoe UI", 9);
            Controls.Add(new Label { Text = "Historique", Font = _title, ForeColor = Color.White, Bounds = new Rectangle(Px(14), Px(9), Width - Px(28), Px(26)) });
            _empty = new Label
            {
                Text = "Rien pour l'instant.\nChaque résultat d'« Optimiser » arrivera ici.", Font = _normal, ForeColor = SwitchForm.Muted,
                Bounds = new Rectangle(Px(14), Px(46), Width - Px(28), Px(60)),
            };
            Controls.Add(_empty);
            _list = new Panel { AutoScroll = true, Bounds = new Rectangle(Px(10), Px(42), Width - Px(14), Height - Px(50)) };
            Controls.Add(_list);
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        private Font NewFont(string family, float points) => new Font(family, points * _scale * 96 / 72, GraphicsUnit.Pixel);

        public void ShowStatus(Status status)
        {
            var entries = status.History;
            // The names are not read again: this panel is the only one that changes them, and one may be being typed.
            if (!entries.Select(e => e.Date).SequenceEqual(_cards.Select(c => c.Date))) Fill(entries, status.FanLadder);
            _empty.Visible = entries.Length == 0;
            if ((DateTime.UtcNow - _askedAt).TotalSeconds > 3) _asked = null;
            var target = status.Target;
            for (int i = 0; i < entries.Length; i++)
            {
                bool used = _asked.HasValue ? _asked == entries[i].Date : target?.Result != null && !target.Learning && entries[i].Same(target.Game, target.Result);
                ShowUse(_cards[i].Use, used, status.PluggedIn && target?.Learning != true);
            }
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
            _list.SuspendLayout();
            foreach (Control old in _list.Controls.Cast<Control>().ToArray()) old.Dispose();
            _cards.Clear();
            _list.AutoScrollPosition = Point.Empty;
            int width = _list.Width - SystemInformation.VerticalScrollBarWidth - Px(4);
            foreach (var entry in entries)
            {
                var date = entry.Date;
                var card = new Panel { BackColor = SwitchForm.CardHover, Bounds = new Rectangle(0, _cards.Count * Px(CardHeight + Gap), width, Px(CardHeight)) };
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
                    Renamed?.Invoke(date, saved);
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
                var use = new Button { FlatStyle = FlatStyle.Flat, ForeColor = Color.White, Font = _normal, Bounds = new Rectangle(Px(8), Px(80), width - Px(16), Px(25)) };
                use.FlatAppearance.BorderSize = 0;
                _help.SetToolTip(use, "Reprend ces réglages, ce ventilateur et cette température dans " + game);
                use.Click += (s, e) =>
                {
                    _asked = date;
                    _askedAt = DateTime.UtcNow;
                    foreach (var other in _cards) ShowUse(other.Use, other.Date == date, true);
                    UseRequested?.Invoke(date);
                };
                card.Controls.Add(use);
                _list.Controls.Add(card);
                _cards.Add(new Card { Date = date, Use = use });
            }
            _list.ResumeLayout();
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
