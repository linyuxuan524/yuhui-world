using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class GestureControlForm : Form
    {
        private readonly NumericUpDown cameraIndex = new NumericUpDown();
        private readonly CheckBox automatic = new CheckBox();
        private readonly Button runButton = new Button();
        private readonly PictureBox preview = new PictureBox();
        private Button installButton;
        private readonly Label status = new Label();
        private readonly Label recognized = new Label();
        private readonly string setupScript;
        private bool running;
        private bool installing;

        internal event Action<int, bool> StartRequested;
        internal event Action StopRequested;
        internal event Action<int> CameraChanged;
        internal event Action<bool> AutomaticChanged;

        internal int CameraIndex { get { return Decimal.ToInt32(cameraIndex.Value); } }
        internal bool AutomaticExecution { get { return automatic.Checked; } }

        internal GestureControlForm(int selectedCamera, bool automaticExecution, string pythonPath, string setupScript)
        {
            this.setupScript = setupScript;
            Text = "电脑本地手势控制";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(640, 680);
            BackColor = Color.FromArgb(7, 20, 31);
            ForeColor = Color.FromArgb(232, 248, 250);
            Font = new Font("Microsoft YaHei UI", 9f);

            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16),
                ColumnCount = 3,
                RowCount = 8,
                BackColor = BackColor
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label
            {
                Text = "电脑摄像头 · 本地识别",
                Dock = DockStyle.Fill,
                Font = new Font(Font, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            layout.Controls.Add(title, 0, 0);
            layout.SetColumnSpan(title, 3);

            Label cameraLabel = new Label { Text = "摄像头编号", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            cameraIndex.Minimum = 0;
            cameraIndex.Maximum = 15;
            cameraIndex.Value = Math.Max(cameraIndex.Minimum, Math.Min(cameraIndex.Maximum, selectedCamera));
            cameraIndex.Dock = DockStyle.Fill;
            cameraIndex.BackColor = Color.FromArgb(13, 37, 53);
            cameraIndex.ForeColor = ForeColor;
            cameraIndex.ValueChanged += delegate { if (CameraChanged != null && !running) CameraChanged(CameraIndex); };
            layout.Controls.Add(cameraLabel, 0, 1);
            layout.Controls.Add(cameraIndex, 1, 1);
            layout.SetColumnSpan(cameraIndex, 2);

            automatic.Text = "识别稳定后自动执行";
            automatic.Checked = automaticExecution;
            automatic.Dock = DockStyle.Fill;
            automatic.ForeColor = ForeColor;
            automatic.CheckedChanged += delegate { if (AutomaticChanged != null) AutomaticChanged(automatic.Checked); };
            layout.Controls.Add(automatic, 0, 2);
            layout.SetColumnSpan(automatic, 3);

            runButton.Text = "启动识别";
            runButton.Dock = DockStyle.Fill;
            runButton.FlatStyle = FlatStyle.Flat;
            runButton.BackColor = Color.FromArgb(13, 37, 53);
            runButton.ForeColor = ForeColor;
            runButton.Click += delegate
            {
                if (running)
                {
                    if (StopRequested != null) StopRequested();
                }
                else if (StartRequested != null)
                {
                    StartRequested(CameraIndex, AutomaticExecution);
                }
            };
            Button setup = new Button
            {
                Text = "安装本地环境",
                Dock = DockStyle.Fill,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(13, 37, 53),
                ForeColor = ForeColor
            };
            setup.Click += delegate { StartSetup(); };
            installButton = setup;
            layout.Controls.Add(runButton, 0, 3);
            layout.Controls.Add(setup, 1, 3);
            layout.SetColumnSpan(setup, 2);

            recognized.Text = "识别：未检测到手势";
            recognized.Dock = DockStyle.Fill;
            recognized.TextAlign = ContentAlignment.MiddleLeft;
            recognized.ForeColor = Color.FromArgb(34, 222, 214);
            layout.Controls.Add(recognized, 0, 4);
            layout.SetColumnSpan(recognized, 3);

            status.Text = "点击启动识别，使用电脑摄像头。首次使用需安装本地环境。";
            status.Dock = DockStyle.Fill;
            status.ForeColor = Color.FromArgb(139, 178, 187);
            status.AutoEllipsis = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            layout.Controls.Add(status, 0, 5);
            layout.SetColumnSpan(status, 3);

            Label guide = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Text = "1 指 → 马赛克    2 指 → 水墨    3 指 → 漫画\n张掌 → 原画 720P    握拳 → 恢复风格\n手心朝摄像头。每次触发后把手移出画面，再做下一手势。" };
            layout.Controls.Add(guide, 0, 6); layout.SetColumnSpan(guide, 3);
            preview.Dock = DockStyle.Fill; preview.SizeMode = PictureBoxSizeMode.Zoom; preview.BackColor = Color.Black;
            layout.Controls.Add(preview, 0, 7); layout.SetColumnSpan(preview, 3);
            FormClosed += delegate { SetPreview(null); };

            Controls.Add(layout);
        }

        internal void SetRunning(bool value)
        {
            running = value;
            runButton.Text = running ? "停止识别" : "启动识别";
            cameraIndex.Enabled = !running;
            installButton.Enabled = !running && !installing;
        }

        internal void SetStatus(string value, bool error)
        {
            status.Text = value ?? String.Empty;
            status.ForeColor = error ? Color.FromArgb(255, 101, 91) : Color.FromArgb(139, 178, 187);
        }

        internal void SetRecognized(string value)
        {
            recognized.Text = "识别：" + (value ?? "未检测到手势");
        }

        private void StartSetup()
        {
            if (installing || running) return;
            if (!File.Exists(setupScript))
            {
                SetStatus("安装脚本不存在：" + setupScript, true);
                return;
            }
            installing = true;
            installButton.Enabled = false;
            runButton.Enabled = false;
            SetStatus("正在后台安装本地识别环境，请等待完成回报。", false);
            string logDirectory = Path.Combine(AppPaths.LocalData, "MosaicConsole", "logs");
            Task.Run(delegate
            {
                string outcome;
                bool failed = true;
                try
                {
                    Directory.CreateDirectory(logDirectory);
                    string logFile = Path.Combine(logDirectory, "gesture-setup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                    ProcessStartInfo start = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + setupScript + "\"",
                        WorkingDirectory = Path.GetDirectoryName(setupScript),
                        UseShellExecute = false, CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    using (StreamWriter log = new StreamWriter(logFile, false, new UTF8Encoding(false)))
                    using (Process setup = new Process { StartInfo = start })
                    {
                        object sync = new object();
                        DataReceivedEventHandler write = delegate(object sender, DataReceivedEventArgs args)
                        { if (args.Data != null) lock (sync) log.WriteLine(args.Data); };
                        setup.OutputDataReceived += write; setup.ErrorDataReceived += write;
                        setup.Start(); setup.BeginOutputReadLine(); setup.BeginErrorReadLine();
                        setup.WaitForExit();
                        failed = setup.ExitCode != 0;
                    }
                    outcome = failed ? "安装失败，请查看日志：" + logFile : "本地环境安装完成，可以启动识别。";
                }
                catch (Exception error) { outcome = "无法安装本地环境：" + error.Message; }
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                try { BeginInvoke(new Action(delegate
                {
                    if (IsDisposed || Disposing) return;
                    installing = false; installButton.Enabled = !running; runButton.Enabled = true;
                    SetStatus(outcome, failed);
                })); }
                catch (InvalidOperationException) { }
            });
        }

        internal void SetPreview(Bitmap image)
        {
            Image old = preview.Image; preview.Image = image;
            if (old != null) old.Dispose();
        }
    }
}
