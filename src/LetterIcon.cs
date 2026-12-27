using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace LenovoPowerSwitch
{
    /// <summary>A white capital L on a coloured rounded square.</summary>
    internal static class LetterIcon
    {
        public static void Draw(Graphics g, Rectangle area, Color color)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (var path = RoundedRectangle(area, area.Width / 5f))
            using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
            g.SmoothingMode = SmoothingMode.None; // the two bars fall on whole pixels: sharp even at 16 x 16
            int size = area.Width, stroke = Math.Max(2, (int)Math.Round(size * 0.18));
            int left = area.X + (int)Math.Round(size * 0.29), top = area.Y + (int)Math.Round(size * 0.19);
            int bottom = area.Y + size - (int)Math.Round(size * 0.19), right = area.X + size - (int)Math.Round(size * 0.25);
            g.FillRectangle(Brushes.White, left, top, stroke, bottom - top);
            g.FillRectangle(Brushes.White, left, bottom - stroke, right - left, stroke);
            g.Restore(state);
        }

        public static GraphicsPath RoundedRectangle(RectangleF r, float radius)
        {
            float d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Bitmap CreateBitmap(Color color, int size)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap)) Draw(g, new Rectangle(0, 0, size, size), color);
            return bitmap;
        }

        public static Icon Create(Color color, int size)
        {
            using (var bitmap = CreateBitmap(color, size))
            {
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (var borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
                }
                finally { Native.DestroyIcon(handle); }
            }
        }
    }
}
