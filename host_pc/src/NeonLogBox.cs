using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MosaicConsole
{
    // Retains native selection, copying and scrolling; adds only a soft text halo.
    internal sealed class NeonLogBox : RichTextBox
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F && m.Msg != 0x0318) return;
            if (!IsHandleCreated || IsDisposed || TextLength == 0 || SelectionLength != 0) return;
            using (Graphics g = m.Msg == 0x0318 && m.WParam != IntPtr.Zero ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int first = GetLineFromCharIndex(GetCharIndexFromPosition(Point.Empty));
                int last = GetLineFromCharIndex(GetCharIndexFromPosition(new Point(Width-1, Height-1)));
                for (int line = first; line <= last; line++)
                {
                    int start = GetFirstCharIndexFromLine(line);
                    if (start < 0) break;
                    int end = GetFirstCharIndexFromLine(line+1);
                    if (end < 0) end = TextLength;
                    string text = Text.Substring(start, end-start).TrimEnd('\r','\n');
                    if (text.Length == 0) continue;
                    Point point = GetPositionFromCharIndex(start);
                    using (GraphicsPath path = new GraphicsPath())
                    using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
                    {
                        path.AddString(text, Font.FontFamily, (int)Font.Style, Font.SizeInPoints*g.DpiY/72f, point, format);
                        using (Pen halo = new Pen(Color.FromArgb(26, ForeColor), 2.5f*g.DpiY/96f)) g.DrawPath(halo,path);
                        if (m.Msg == 0x0318)
                            using (Brush core = new SolidBrush(ForeColor)) g.FillPath(core,path);
                    }
                }
            }
        }
    }
}
