using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// The progress of "Optimiser" on top of the game, at the top right. An ordinary window that lets the clicks through and
    /// never takes the keyboard: nothing is added to the game, so it cannot be seen over a true exclusive full screen.
    /// </summary>
    internal sealed class Overlay : Form
    {
        private const int WidthPoints = 330, HeightPoints = 84;

        private readonly float _scale;
        private readonly Font _bold, _normal;
        private string _title = "", _first = "", _second = "";
        private double _progress;
        private DateTime _until;

        public Overlay(float scale)
        {
            _scale = scale;
            Text = "LenovoPowerSwitch Optimiser";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = SwitchForm.Background;
            Opacity = 0.88;
            Size = new Size(Px(WidthPoints), Px(HeightPoints));
            _bold = new Font("Segoe UI Semibold", 11 * scale * 96 / 72, GraphicsUnit.Pixel);
            _normal = new Font("Segoe UI", 9 * scale * 96 / 72, GraphicsUnit.Pixel);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int TopMost = 0x8, Transparent = 0x20, ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x8000000;
                var parameters = base.CreateParams;
                parameters.ExStyle |= TopMost | Transparent | ToolWindow | Layered | NoActivate;
                return parameters;
            }
        }

        private int Px(float value) => (int)Math.Round(value * _scale);

        /// <summary>To be called after each reading.</summary>
        public void ShowStatus(Status status)
        {
            var target = status.Target;
            if (target?.Learning == true)
            {
                _until = DateTime.MinValue;
                string readings = (target.Fps >= 1 ? Math.Round(target.Fps) + " FPS, " : "") + (status.Fan.HasValue ? SwitchForm.Rpm(status.Fan.Value) : "");
                if (target.WaitsForGame) Put("Optimiser en pause", "Reviens dans le jeu, sur la même scène.", Math.Round(100 * target.Progress) + " % appris", target.Progress);
                else Put("Optimiser : " + Math.Round(100 * target.Progress) + " %", status.Limit.State == LimitState.StillThere ? "Relance le jeu : il garde la limite de " + status.Limit.Old + " FPS." : target.Step, "Encore " + target.MinutesLeft + " min environ. " + readings, target.Progress);
            }
            else if (DateTime.UtcNow >= _until) Hide();
            else Raise();
        }

        /// <summary>Stays for a while after the end.</summary>
        public void ShowResult(string answer)
        {
            _until = DateTime.UtcNow.AddSeconds(30);
            Put("Optimiser a terminé", answer, "", 1);
        }

        private void Put(string title, string first, string second, double progress)
        {
            _title = title;
            _first = first;
            _second = second;
            _progress = progress;
            // On the screen of the game.
            var area = Screen.FromHandle(GetForegroundWindow()).Bounds;
            Location = new Point(area.Right - Width - Px(12), area.Top + Px(12));
            if (!Visible) Show();
            Raise();
            Invalidate();
        }

        /// <summary>Above a game that has come in front meanwhile.</summary>
        private void Raise()
        {
            const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            using (var brush = new SolidBrush(SwitchForm.CardHover)) g.FillRectangle(brush, 0, Height - Px(5), Width, Px(5));
            using (var brush = new SolidBrush(PowerMode.Custom.Color())) g.FillRectangle(brush, 0, Height - Px(5), (int)(Width * _progress), Px(5));
            const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            int left = Px(12), width = Width - 2 * left;
            TextRenderer.DrawText(g, _title, _bold, new Rectangle(left, Px(7), width, Px(22)), Color.White, Flags);
            // The answer at the end may need both lines.
            if (_second == "") TextRenderer.DrawText(g, _first, _normal, new Rectangle(left, Px(32), width, Px(42)), Color.White, Flags | TextFormatFlags.WordBreak);
            else
            {
                TextRenderer.DrawText(g, _first, _normal, new Rectangle(left, Px(32), width, Px(20)), Color.White, Flags);
                TextRenderer.DrawText(g, _second, _normal, new Rectangle(left, Px(53), width, Px(20)), SwitchForm.Muted, Flags);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bold.Dispose();
                _normal.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
