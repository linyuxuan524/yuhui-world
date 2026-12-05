using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class FpsChart : Control
    {
        private const int QualificationFps = 17;
        private readonly List<int> values = new List<int>();
        private readonly Color accent = Color.FromArgb(55, 248, 229);
        private readonly Color threshold = Color.FromArgb(255, 184, 84);
        public FpsChart()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(10, 29, 43);
            MinimumSize = new Size(250, 130);
        }
        public void AddValue(int value)
        {
            values.Add(value);
            if (values.Count > 90) values.RemoveAt(0);
            Invalidate();
        }
        public void ClearValues() { values.Clear(); Invalidate(); }
        internal static void CalculateScale(IList<int> samples, out int min, out int max, out int step)
        {
            if (samples.Count == 0) { min = 0; max = 35; step = 7; return; }
            // Retain the qualification reference and the entire visible sample window.
            double low = QualificationFps, high = QualificationFps;
            foreach (int value in samples) { low = Math.Min(low, value); high = Math.Max(high, value); }
            double padding = Math.Max(1, (high - low) * .12);
            double span = Math.Max(6, high - low + padding * 2);
            double lower = Math.Max(0, (low + high - span) / 2);
            double upper = Math.Max(high + padding, lower + span);
            double rawStep = (upper - lower) / 6;
            double power = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
            double fraction = rawStep / power;
            step = (int)Math.Max(1, power * (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10));
            min = (int)Math.Floor(lower / step) * step;
            max = (int)Math.Ceiling(upper / step) * step;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = g.DpiX / 96f;
            RectangleF plot = new RectangleF(45*s, 32*s, Math.Max(20, Width-65*s), Math.Max(20, Height-54*s));
            int min, max, step;
            CalculateScale(values, out min, out max, out step);
            float range = max - min;
            using (Pen grid = new Pen(Color.FromArgb(38, 63, 172, 184)))
            using (Pen minor = new Pen(Color.FromArgb(15, 63, 172, 184)))
            using (Font tick = new Font("Segoe UI", 8f))
            using (Font title = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            {
                for (float x = plot.Left; x <= plot.Right; x += 24*s) g.DrawLine(minor, x, plot.Top, x, plot.Bottom);
                for (float y = plot.Top; y <= plot.Bottom; y += 12*s) g.DrawLine(minor, plot.Left, y, plot.Right, y);
                for (int tickValue = min; tickValue <= max; tickValue += step)
                {
                    float y = plot.Bottom - plot.Height * (tickValue - min) / range;
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    NeonPaint.Text(g, tickValue.ToString(), tick, new RectangleF(3*s,y-7*s,38*s,14*s), Color.FromArgb(153,225,234), false,.2f);
                }
                NeonPaint.Text(g, "不同源新结果 FPS", title, new RectangleF(plot.Left, 0, plot.Width, 24*s), Color.FromArgb(219,247,250),false,.15f);
                NeonPaint.Text(g, "纵轴自动缩放", tick, new RectangleF(plot.Right-92*s, 0, 92*s, 24*s), Color.FromArgb(139,178,187),false,.1f);
            }
            float thresholdY = plot.Bottom - plot.Height * (QualificationFps - min) / range;
            // All halo layers share the same physical dash length.
            foreach (float width in new float[] {7,4,1.3f})
                using (Pen p = new Pen(Color.FromArgb(width > 2 ? 30 : 240, threshold), width*s))
                {
                    p.DashPattern = new float[] {5/width, 4/width};
                    g.DrawLine(p, plot.Left,thresholdY,plot.Right,thresholdY);
                }
            using (Font font = new Font("Segoe UI",8f))
                NeonPaint.Text(g,QualificationFps+" FPS",font,new RectangleF(plot.Right-46*s,thresholdY-18*s,46*s,14*s),threshold,false,.3f);
            if (values.Count < 2)
            {
                using (Font font = new Font("Microsoft YaHei UI",9f))
                    NeonPaint.Text(g,"等待设备遥测",font,new RectangleF(plot.Left,plot.Top,plot.Width,plot.Height*.6f),Color.FromArgb(95,145,159),true,.12f);
                return;
            }
            PointF[] points = new PointF[values.Count];
            for (int i = 0; i < values.Count; i++)
                points[i] = new PointF(plot.Left + plot.Width*i/(values.Count-1), plot.Bottom-plot.Height*(values[i]-min)/range);
            using (GraphicsPath area = new GraphicsPath())
            {
                area.AddLines(points);
                area.AddLine(points[points.Length-1],new PointF(plot.Right,plot.Bottom));
                area.AddLine(new PointF(plot.Right,plot.Bottom),new PointF(plot.Left,plot.Bottom));
                area.CloseFigure();
                using (Brush fill = new LinearGradientBrush(plot,Color.FromArgb(36,accent),Color.FromArgb(0,accent),90f)) g.FillPath(fill,area);
            }
            using (GraphicsPath trace = new GraphicsPath())
            {
                trace.AddLines(points);
                NeonPaint.Halo(g,trace,accent,s);
                using (Pen line = new Pen(accent,2.2f*s)) g.DrawPath(line,trace);
            }
            PointF last = points[points.Length-1];
            using (Brush halo = new SolidBrush(Color.FromArgb(50,accent))) g.FillEllipse(halo,last.X-7*s,last.Y-7*s,14*s,14*s);
            using (Brush core = new SolidBrush(Color.FromArgb(214,255,249))) g.FillEllipse(core,last.X-2*s,last.Y-2*s,4*s,4*s);
        }
    }
}
