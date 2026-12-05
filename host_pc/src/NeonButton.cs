using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class NeonButton : Button
    {
        public bool Primary { get; set; }
        private bool hovering;
        private float hoverAmount;
        private double animationSeconds;
        internal bool Busy { get; set; }
        internal bool MotionEnabled { get; set; }
        internal void Animate(double seconds, double elapsed, bool enabled)
        {
            MotionEnabled = enabled;
            float target = hovering && Enabled ? 1f : 0f;
            float previous = hoverAmount;
            hoverAmount = enabled ? previous + (target - previous) * (float)(1 - Math.Exp(-elapsed * 14)) : target;
            if (Math.Abs(hoverAmount - target) < .005f) hoverAmount = target;
            animationSeconds = seconds;
            if (previous != hoverAmount || Busy || Primary) Invalidate();
        }
        private static Color Blend(Color from, Color to, float amount)
        {
            return Color.FromArgb((int)(from.R + (to.R - from.R) * amount), (int)(from.G + (to.G - from.G) * amount), (int)(from.B + (to.B - from.B) * amount));
        }
        public NeonButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            MotionEnabled = true;
        }
        protected override void OnMouseEnter(EventArgs e) { hovering = true; if (!MotionEnabled) hoverAmount = 1; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; if (!MotionEnabled) hoverAmount = 0; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent == null || Parent.BackColor.A == 0 ? Color.FromArgb(10, 29, 43) : Parent.BackColor);
            float s = g.DpiX / 96f;
            RectangleF r = new RectangleF(4 * s, 4 * s, Width - 8 * s - 1, Height - 8 * s - 1);
            if (r.Width <= 0 || r.Height <= 0) return;
            Color cyan = Color.FromArgb(48, 239, 230);
            bool filled = Primary || BackColor.G > 120;
            using (GraphicsPath p = NeonPaint.Round(r, 3 * s))
            {
                float pulse = MotionEnabled && Primary ? .9f + .25f * (float)Math.Sin(animationSeconds * 2) : 1f;
                if (Busy || Enabled && (filled || hoverAmount > 0)) NeonPaint.Halo(g, p, cyan, .8f * s, filled || Busy ? pulse : hoverAmount);
                Color top = filled ? Color.FromArgb(49, 232, 225) : Color.FromArgb(19, 51, 68);
                Color bottom = filled ? Color.FromArgb(6, 156, 172) : Color.FromArgb(10, 29, 43);
                top = Blend(top, filled ? Color.FromArgb(123, 255, 246) : Color.FromArgb(27, 94, 109), hoverAmount);
                using (Brush glass = new LinearGradientBrush(r, top, bottom, 90f)) g.FillPath(glass, p);
                if (Busy && MotionEnabled)
                {
                    // Indeterminate light sweep: indicates activity, never a progress percentage.
                    GraphicsState state = g.Save();
                    g.SetClip(p);
                    float width = r.Width * .55f;
                    float left = r.Left - width + (float)((animationSeconds / 1.8) % 1) * (r.Width + 2 * width);
                    RectangleF band = new RectangleF(left, r.Top, width, r.Height);
                    using (LinearGradientBrush sweep = new LinearGradientBrush(band, Color.Transparent, Color.Transparent, 0f))
                    {
                        ColorBlend colors = new ColorBlend();
                        colors.Colors = new Color[] { Color.FromArgb(0, cyan), Color.FromArgb(150, Color.White), Color.FromArgb(0, cyan) };
                        colors.Positions = new float[] { 0, .5f, 1 };
                        sweep.InterpolationColors = colors;
                        g.FillRectangle(sweep, band);
                    }
                    g.Restore(state);
                }
                using (Pen pen = new Pen(Enabled ? cyan : Color.FromArgb(55, 106, 122), s)) g.DrawPath(pen, p);
            }
            Color text = !Enabled && !Busy ? Color.FromArgb(139, 174, 181) : filled ? Color.FromArgb(4, 34, 47) : Color.FromArgb(226, 249, 250);
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Round(RectangleF.Inflate(r, -3, -3)), text, BackColor);
        }
    }
}
