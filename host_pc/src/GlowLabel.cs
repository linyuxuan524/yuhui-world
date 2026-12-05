using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class GlowLabel : Label
    {
        public Color GlowColor { get; set; }
        public GlowLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Transparent;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float pad = 7 * e.Graphics.DpiX / 96f;
            NeonPaint.Text(e.Graphics, Text, Font, new RectangleF(pad, pad, Width - 2 * pad, Height - 2 * pad), ForeColor, false, .85f);
        }
    }
}
