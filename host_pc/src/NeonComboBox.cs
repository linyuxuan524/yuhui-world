using System;
using System.Drawing;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class NeonComboBox : ComboBox
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F && m.Msg != 0x0317 && m.Msg != 0x0318) return;
            if (!IsHandleCreated || IsDisposed) return;
            using (Graphics g = m.Msg != 0x000F && m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle))
            {
                Rectangle area = ClientRectangle;
                using (Brush bg = new SolidBrush(Color.FromArgb(13, 37, 53))) g.FillRectangle(bg, area);
                using (Pen border = new Pen(Color.FromArgb(54, 186, 205))) g.DrawRectangle(border, 0, 0, Width-1, Height-1);
                int arrow = SystemInformation.VerticalScrollBarWidth;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(5, 0, Math.Max(1, Width-arrow-5), Height), ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                int x = Width-arrow/2-2, y = Height/2;
                using (Brush ink = new SolidBrush(ForeColor)) g.FillPolygon(ink, new Point[] { new Point(x-4,y-2), new Point(x+4,y-2), new Point(x,y+2) });
            }
        }
    }
}
