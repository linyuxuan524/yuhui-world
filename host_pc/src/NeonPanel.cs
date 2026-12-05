using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class NeonPanel : Panel
    {
        public Color GlowColor { get; set; }
        public bool Glow { get; set; }
        public bool OrbitLight { get; set; }
        public double OrbitOffset { get; set; }
        private float glowIntensity = 1f;
        private bool orbitRunning;
        private double orbitPhase;
        private RectangleF orbitBounds;
        private PointF[] orbitPoints;
        private float[] orbitDistances;
        internal void Animate(double seconds, bool enabled)
        {
            glowIntensity = enabled ? .75f + .45f * (float)(.5 + .5 * Math.Sin(seconds * Math.PI / 2.4)) : 1f;
            orbitRunning = enabled && OrbitLight;
            orbitPhase = (seconds / 4.8 + OrbitOffset) % 1;
            // Repaint the glow perimeter only; leave telemetry and terminal contents alone.
            int strip = Math.Max(16, Font.Height);
            Invalidate(new Rectangle(0, 0, Width, strip), false);
            Invalidate(new Rectangle(0, Height - strip, Width, strip), false);
            Invalidate(new Rectangle(0, strip, strip, Math.Max(0, Height - 2 * strip)), false);
            Invalidate(new Rectangle(Width - strip, strip, strip, Math.Max(0, Height - 2 * strip)), false);
        }
        public NeonPanel()
        {
            GlowColor = Color.FromArgb(58, 241, 231);
            Glow = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(10, 29, 43);
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent == null ? Color.FromArgb(7, 20, 31) : Parent.BackColor);
            if (Width < 20 || Height < 20) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = g.DpiX / 96f;
            RectangleF r = new RectangleF(6 * s, 6 * s, Width - 12 * s - 1, Height - 12 * s - 1);
            using (GraphicsPath edge = NeonPaint.Round(r, 5 * s))
            {
                if (Glow) NeonPaint.Halo(g, edge, GlowColor, s, glowIntensity);
                using (LinearGradientBrush glass = new LinearGradientBrush(r, Color.FromArgb(19, 48, 66), BackColor, 80f)) g.FillPath(glass, edge);
                using (Pen border = new Pen(Color.FromArgb((int)(180 * glowIntensity), GlowColor), 1.2f * s)) g.DrawPath(border, edge);
                if (orbitRunning) DrawOrbit(g, edge, r, s);
                else using (Pen light = new Pen(Color.FromArgb(240, GlowColor), 2 * s))
                {
                    g.DrawLine(light, r.Left + 8 * s, r.Top, r.Left + Math.Min(62 * s, r.Width / 3), r.Top);
                    g.DrawLine(light, r.Right, r.Bottom - 22 * s, r.Right, r.Bottom - 6 * s);
                }
            }
        }

        private void DrawOrbit(Graphics g, GraphicsPath edge, RectangleF bounds, float scale)
        {
            // Cache arc-length coordinates, so the light keeps a constant speed through corners.
            if (orbitPoints == null || orbitBounds != bounds)
            {
                using (GraphicsPath flattened = (GraphicsPath)edge.Clone())
                {
                    flattened.Flatten(null, .15f * scale);
                    PointF[] points = flattened.PathPoints;
                    orbitPoints = new PointF[points.Length + 1];
                    Array.Copy(points, orbitPoints, points.Length);
                    orbitPoints[points.Length] = points[0];
                }
                orbitDistances = new float[orbitPoints.Length];
                for (int i = 1; i < orbitPoints.Length; i++)
                {
                    float dx = orbitPoints[i].X - orbitPoints[i - 1].X;
                    float dy = orbitPoints[i].Y - orbitPoints[i - 1].Y;
                    orbitDistances[i] = orbitDistances[i - 1] + (float)Math.Sqrt(dx * dx + dy * dy);
                }
                orbitBounds = bounds;
            }
            float length = orbitDistances[orbitDistances.Length - 1];
            float head = (float)orbitPhase * length;
            float tail = length * .25f;
            const int segments = 40;
            using (Pen halo = new Pen(GlowColor, 10 * scale))
            using (Pen bloom = new Pen(GlowColor, 5 * scale))
            using (Pen core = new Pen(GlowColor, 2 * scale))
            {
                halo.StartCap = halo.EndCap = LineCap.Round;
                bloom.StartCap = bloom.EndCap = LineCap.Round;
                core.StartCap = core.EndCap = LineCap.Flat;
                PointF previous = OrbitPoint(head - tail, length);
                for (int i = 1; i <= segments; i++)
                {
                    float intensity = (float)i / segments;
                    intensity *= intensity;
                    PointF next = OrbitPoint(head - tail + tail * i / segments, length);
                    halo.Color = Color.FromArgb((int)(38 * intensity), GlowColor);
                    bloom.Color = Color.FromArgb((int)(95 * intensity), GlowColor);
                    Color hot = Color.FromArgb(GlowColor.R + (int)((255 - GlowColor.R) * intensity * .8f),
                        GlowColor.G + (int)((255 - GlowColor.G) * intensity * .8f),
                        GlowColor.B + (int)((255 - GlowColor.B) * intensity * .8f));
                    core.Color = Color.FromArgb((int)(255 * intensity), hot);
                    g.DrawLine(halo, previous, next);
                    g.DrawLine(bloom, previous, next);
                    g.DrawLine(core, previous, next);
                    previous = next;
                }
            }
        }

        private PointF OrbitPoint(float distance, float length)
        {
            distance = (distance % length + length) % length;
            int index = Array.BinarySearch(orbitDistances, distance);
            if (index >= 0) return orbitPoints[index];
            index = ~index;
            float fraction = (distance - orbitDistances[index - 1]) / (orbitDistances[index] - orbitDistances[index - 1]);
            PointF from = orbitPoints[index - 1], to = orbitPoints[index];
            return new PointF(from.X + (to.X - from.X) * fraction, from.Y + (to.Y - from.Y) * fraction);
        }
    }
}
