using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace MosaicConsole
{
    internal static class NeonPaint
    {
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        public static void Halo(Graphics g, GraphicsPath path, Color color, float scale)
        {
            Halo(g, path, color, scale, 1f);
        }
        public static void Halo(Graphics g, GraphicsPath path, Color color, float scale, float intensity)
        {
            for (int i = 6; i >= 1; i--)
                using (Pen pen = new Pen(Color.FromArgb(Math.Min(255, (int)((12 + (6 - i) * 5) * intensity)), color), i * 2 * scale))
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawPath(pen, path);
                }
        }
        public static void Text(Graphics g, string text, Font font, RectangleF bounds, Color color, bool centered, float strength)
        {
            if (String.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0) return;
            using (GraphicsPath path = new GraphicsPath())
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                path.AddString(text, font.FontFamily, (int)font.Style, font.SizeInPoints * g.DpiY / 72f, PointF.Empty, format);
                RectangleF ink = path.GetBounds();
                using (Matrix move = new Matrix())
                {
                    move.Translate(bounds.Left - ink.Left + (centered ? (bounds.Width - ink.Width) / 2 : 0), bounds.Top - ink.Top + (bounds.Height - ink.Height) / 2);
                    path.Transform(move);
                }
                Halo(g, path, color, strength * g.DpiY / 96f);
                using (Brush fill = new SolidBrush(color)) g.FillPath(fill, path);
            }
        }
    }
}
