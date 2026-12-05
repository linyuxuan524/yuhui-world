using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (Array.IndexOf(args, "--microphone-settings") >= 0)
                using (SpeechSettingsForm dialog = new SpeechSettingsForm()) dialog.ShowDialog();
            if (args.Length >= 2 && (args[0] == "--screenshot" || args[0] == "--preview-screenshot"))
            {
                try
                {
                    using (MainForm form = new MainForm())
                    {
                        form.Show();
                        if (args.Length >= 4) form.Size = new Size(Int32.Parse(args[2]), Int32.Parse(args[3]));
                        if (args[0] == "--preview-screenshot") form.ShowVisualPreview();
                        Application.DoEvents();
                        form.Refresh();
                        using (Bitmap image = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(image, new Rectangle(0, 0, form.Width, form.Height));
                            image.Save(args[1], ImageFormat.Png);
                        }
                        form.Close();
                    }
                }
                catch (Exception error)
                {
                    try { File.WriteAllText(args[1] + ".error.txt", error.ToString()); }
                    catch { }
                    Environment.ExitCode = 1;
                }
                return;
            }
            MainForm main = new MainForm();
            main.Text += " · 百炼中文语音版";
            Application.Run(main);
        }
    }
}
