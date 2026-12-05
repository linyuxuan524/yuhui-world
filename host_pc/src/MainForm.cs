using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Speech.Recognition;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed partial class MainForm : Form
    {
        private static readonly Color Background = Color.FromArgb(7, 20, 31);
        private static readonly Color Surface = Color.FromArgb(10, 29, 43);
        private static readonly Color SurfaceRaised = Color.FromArgb(13, 37, 53);
        private static readonly Color Ink = Color.FromArgb(232, 248, 250);
        private static readonly Color Muted = Color.FromArgb(139, 178, 187);
        private static readonly Color Accent = Color.FromArgb(34, 222, 214);
        private static readonly Color AccentSoft = Color.FromArgb(17, 78, 83);
        private static readonly Color Warning = Color.FromArgb(255, 177, 73);
        private static readonly Color Danger = Color.FromArgb(255, 101, 91);
        private static readonly Color Border = Color.FromArgb(28, 117, 139);
        private static readonly Color Grid = Color.FromArgb(20, 70, 85);

        private readonly ComboBox portBox = new NeonComboBox();
        private readonly Button refreshButton = new NeonButton();
        private readonly Button autoDetectButton = new NeonButton();
        private readonly Button connectButton = new NeonButton();
        private readonly NeonButton downloadButton = new NeonButton { Primary = true };
        private readonly TextBox bitstreamBox = new TextBox();
        private readonly TextBox firmwareBox = new TextBox();
        private readonly TextBox debugConfigBox = new TextBox();
        private readonly Label bitstreamMeta = new Label();
        private readonly Label firmwareMeta = new Label();
        private readonly Label debugConfigMeta = new Label();
        private readonly Label artifactSummary = new Label();
        private readonly CheckBox onlyBitstreamCheck = new CheckBox();
        private readonly Label connectionLabel = new Label();
        private readonly Label runtimeLabel = new Label();
        private readonly GlowLabel captureValue = new GlowLabel();
        private readonly GlowLabel processValue = new GlowLabel();
        private readonly GlowLabel publishValue = new GlowLabel();
        private readonly GlowLabel hdmiValue = new GlowLabel();
        private readonly Label captureSub = new Label();
        private readonly Label processSub = new Label();
        private readonly Label publishSub = new Label();
        private readonly Label hdmiSub = new Label();
        
        private readonly Label healthLabel = new Label();
        private readonly Label sourceLabel = new Label();
        private readonly Label queueLabel = new Label();
        private readonly Label modelLabel = new Label();
        private readonly Button styleButton = new NeonButton();
        private readonly Button originalButton = new NeonButton();
        private readonly ComboBox serialModeBox = new NeonComboBox();
        private readonly TextBox agentInput = new TextBox();
        private readonly Button agentProposeButton = new NeonButton();
        private readonly Button agentConfirmButton = new NeonButton { Primary = true };
        private readonly Button agentUndoButton = new NeonButton();
        private readonly Button agentVoiceButton = new NeonButton();
        private readonly Button agentStatusButton = new NeonButton();
        private readonly Button agentCapabilityButton = new NeonButton();
        private readonly Button gestureControlButton = new NeonButton();
        private readonly Label agentPlanLabel = new Label();
        private readonly Label agentStageLabel = new Label();
        private readonly Label speechStatusLabel = new Label();
        private readonly ProgressBar speechLevelBar = new ProgressBar();
        private readonly RichTextBox logBox = new NeonLogBox();
        private readonly FpsChart fpsChart = new FpsChart();
        private readonly System.Windows.Forms.Timer staleTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer animationTimer = new System.Windows.Forms.Timer();
        private readonly Stopwatch animationClock = new Stopwatch();
        private readonly List<NeonPanel> animatedPanels = new List<NeonPanel>();
        private readonly List<NeonButton> animatedButtons = new List<NeonButton>();
        private readonly CheckBox motionCheck = new CheckBox();
        private double lastAnimationTime;
        private double lastPanelTime;
        private float lampPulse = 1f;
        private bool lampActive;
        private FrameParser parser = new FrameParser();
        private readonly TriModelLineBuffer triLineBuffer = new TriModelLineBuffer();
        private readonly object serialLock = new object();

        private SerialPort serial;
        private byte sequence;
        private DateTime lastFrameAt = DateTime.MinValue;
        private DateTime serialOpenedAt = DateTime.MinValue;
        private bool downloading;
        private bool probing;
        private bool noResponseLogged;
        private bool serialUsesTriProtocol;
        private TriModelStatus triStatus;
        private DateTime lastTriStatusAt = DateTime.MinValue;
        private int triCurrentModel = -1;
        private int triPreviousModel = -1;
        private int agentPendingModel = -1;
        private int agentRequestedModel = -1;
        private int agentModelBeforeCommand = -1;
        private int agentEpochBeforeCommand = -1;
        private bool agentAwaitingDeploy;
        private bool triHasDeployBaseline;
        private SpeechRecognitionEngine speechEngine;
        private MicrophoneInput speechMicrophone;
        private LocalVoiceSession localSpeech;
        private CloudVoiceSession cloudSpeech;
        private bool speechDecoding;
        private int speechDecodeTicket, speechTextVersion, speechTextAtStart;
        private bool speechActive;
        private bool speechResultReceived;
        private int speechAudioLevel;
        private int speechPeakLevel;
        private bool agentDisplayEvidencePending;
        private bool triAwaitingDisplayBaseline;
        private UInt32 agentDisplayBaseline;
        private DateTime lastTriStatusQueryAt = DateTime.MinValue;
        private DateTime agentCommandSentAt = DateTime.MinValue;
        private int agentPlanModel = -1;
        private int agentPlanExpectedModel = -1;
        private int agentPlanExpectedEpoch = -1;
        private readonly string hostRoot;
        private readonly string settingsFile;
        private string savedBitstream;
        private string savedFirmware;
        private string savedDebugConfig;
        private string gesturePython;
        private GestureControlForm gestureControlForm;
        private string efinityHome = @"D:\FPGA\efinity-2026.1.132-windows-x64\efinity\2026.1";
        private string openOcdPath = @"D:\Efinity RISC-V IDE 2026.1\openocd\bin\openocd.exe";
        private Action<char> triCommandWriter;
        private Func<bool> triConnectionProbe;

        public MainForm()
        {
            triCommandWriter=WriteTriByteToSerial;
            triConnectionProbe=delegate { return serialUsesTriProtocol && serial!=null && serial.IsOpen; };
            hostRoot = FindHostRoot();
            gesturePython = Path.Combine(hostRoot, "gesture", ".venv", "Scripts", "python.exe");
            settingsFile = Path.Combine(AppPaths.LocalData, "MosaicConsole", "settings.ini");
            LoadSettings();
            Text = "Mosaic Console v0.9.1 · 150MHz 全屏 / 语音 / 本地手势";
            Icon = SystemIcons.Application;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1080, 820);
            Size = new Size(1240, 980);
            BackColor = Background;
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            BuildInterface();
            CollectAnimatedControls(this);
            animationTimer.Interval = 40;
            animationTimer.Tick += delegate
            {
                double now = animationClock.Elapsed.TotalSeconds;
                AnimateInterface(now, Math.Min(.1, now - lastAnimationTime));
                lastAnimationTime = now;
            };
            Shown += delegate { UpdateAnimationPlayback(); };
            Resize += delegate { UpdateAnimationPlayback(); };
            VisibleChanged += delegate { UpdateAnimationPlayback(); };
            SetDefaultArtifactPaths();
            UpdateArtifactMeta(bitstreamBox, bitstreamMeta);
            UpdateArtifactMeta(firmwareBox, firmwareMeta);
            UpdateArtifactMeta(debugConfigBox, debugConfigMeta);
            RefreshPorts();
            staleTimer.Interval = 500;
            staleTimer.Tick += delegate { UpdateSpeechMeter(); CheckConnectionFreshness(); };
            staleTimer.Start();
            FormClosing += delegate
            {
                StopGesture();
                GestureControlForm window = gestureControlForm;
                if (window != null) { window.Close(); window.Dispose(); gestureControlForm = null; }
                DisconnectSerial();
            };
            AppendLog("上位机已就绪。");
        }

        private void CollectAnimatedControls(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                NeonPanel panel = control as NeonPanel;
                NeonButton button = control as NeonButton;
                if (panel != null) animatedPanels.Add(panel);
                if (button != null) animatedButtons.Add(button);
                CollectAnimatedControls(control);
            }
        }

        private void UpdateAnimationPlayback()
        {
            if (IsDisposed || Disposing) return;
            bool play = motionCheck.Checked && Visible && WindowState != FormWindowState.Minimized;
            if (play) { animationClock.Start(); animationTimer.Start(); }
            else { animationTimer.Stop(); animationClock.Stop(); }
            if (!motionCheck.Checked) AnimateInterface(animationClock.Elapsed.TotalSeconds, 0);
        }

        private void AnimateInterface(double seconds, double elapsed)
        {
            bool motion = motionCheck.Checked;
            downloadButton.Busy = downloading;
            ((NeonButton)autoDetectButton).Busy = probing;
            foreach (NeonButton button in animatedButtons) button.Animate(seconds, elapsed, motion);
            bool updatePanels = !motion || seconds - lastPanelTime >= .08;
            foreach (NeonPanel panel in animatedPanels)
            {
                if (panel.OrbitLight || updatePanels) panel.Animate(seconds, motion);
            }
            if (updatePanels) lastPanelTime = seconds;
            lampPulse = motion && lampActive ? .65f + .35f * (float)(.5 + .5 * Math.Sin(seconds * Math.PI)) : 1f;
            if (lampActive || !motion) connectionLabel.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopGesture(); gestureTimer.Dispose();
                animationTimer.Dispose();
                animationClock.Stop();
                staleTimer.Dispose();
                StopSpeech();
            }
            base.Dispose(disposing);
        }

        private void BuildInterface()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 176));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            Controls.Add(root);
            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildArtifactPicker(), 0, 1);
            root.Controls.Add(BuildMetrics(), 0, 2);
            root.Controls.Add(BuildWorkspace(), 0, 3);
            root.Controls.Add(BuildLog(), 0, 4);
            root.Controls.Add(BuildFooter(), 0, 5);
        }

        private Control BuildHeader()
        {
            Panel header = new NeonPanel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(16, 3, 16, 0), Padding = new Padding(28, 14, 18, 10) };
            Label title = new Label
            {
                Text = "Mosaic Console",
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold),
                BackColor = Color.Transparent,
                ForeColor = Ink,
                Location = new Point(22, 10)
            };
            Label subtitle = new Label
            {
                Text = "TI60F225  /  REAL-TIME STYLE TRANSFER",
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                ForeColor = Muted,
                Location = new Point(24, 45)
            };
            header.Controls.Add(title);
            header.Controls.Add(subtitle);

            FlowLayoutPanel tools = new FlowLayoutPanel
            {
                BackColor = Color.Transparent,
                Dock = DockStyle.Right,
                Width = 720,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 10, 0, 0)
            };
            portBox.DropDownStyle = ComboBoxStyle.DropDownList;
            portBox.Width = 112;
            portBox.Height = 34;
            portBox.Margin = new Padding(0, 4, 6, 0);
            portBox.BackColor = SurfaceRaised;
            portBox.ForeColor = Ink;
            portBox.FlatStyle = FlatStyle.Flat;
            portBox.DrawMode = DrawMode.OwnerDrawFixed;
            portBox.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                using (Brush fill = new SolidBrush(SurfaceRaised)) e.Graphics.FillRectangle(fill, e.Bounds);
                string name = e.Index >= 0 ? portBox.Items[e.Index].ToString() : portBox.Text;
                TextRenderer.DrawText(e.Graphics, name, portBox.Font, e.Bounds, Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
            };
            StyleCommandButton(refreshButton, "刷新", false, 62);
            StyleCommandButton(autoDetectButton, "自动识别", false, 92);
            StyleCommandButton(connectButton, "连接串口", false, 98);
            StyleCommandButton(downloadButton, "下载并启动", true, 124);
            refreshButton.Click += delegate { RefreshPorts(); };
            autoDetectButton.Click += delegate { StartAutoDetect(); };
            connectButton.Click += delegate { ToggleSerial(); };
            downloadButton.Click += delegate { StartDownload(); };
            connectionLabel.AutoSize = false;
            connectionLabel.Size = new Size(102, 32);
            connectionLabel.Margin = new Padding(10, 4, 0, 0);
            connectionLabel.TextAlign = ContentAlignment.MiddleCenter;
            connectionLabel.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            SetConnectionState("未连接", Color.FromArgb(255, 101, 91), Color.FromArgb(37, 28, 37));
            tools.Controls.Add(portBox);
            tools.Controls.Add(refreshButton);
            tools.Controls.Add(autoDetectButton);
            tools.Controls.Add(connectButton);
            tools.Controls.Add(downloadButton);
            tools.Controls.Add(connectionLabel);
            header.Controls.Add(tools);
            return header;
        }

        private Control BuildArtifactPicker()
        {
            Panel panel = new NeonPanel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(16, 4, 16, 0), Padding = new Padding(18, 12, 18, 10) };
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 31));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 31));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            AddArtifactField(layout, "FPGA 位流", ".bit", bitstreamBox, bitstreamMeta, 0, BrowseBitstream, Color.FromArgb(35, 112, 165));
            AddArtifactField(layout, "主机固件", ".elf", firmwareBox, firmwareMeta, 1, BrowseFirmware, Color.FromArgb(113, 91, 165));
            AddArtifactField(layout, "调试配置", ".cfg", debugConfigBox, debugConfigMeta, 2, BrowseDebugConfig, Color.FromArgb(191, 116, 38));
            onlyBitstreamCheck.Text = "仅下载 FPGA 位流（通用工程模式，不启动 Mosaic 固件）";
            onlyBitstreamCheck.AutoSize = false;
            onlyBitstreamCheck.Dock = DockStyle.Fill;
            onlyBitstreamCheck.ForeColor = Muted;
            onlyBitstreamCheck.Padding = new Padding(0);
            onlyBitstreamCheck.Margin = new Padding(3, 0, 0, 0);
            onlyBitstreamCheck.TextAlign = ContentAlignment.MiddleLeft;
            onlyBitstreamCheck.CheckedChanged += delegate { firmwareBox.Enabled = debugConfigBox.Enabled = !onlyBitstreamCheck.Checked; };
            layout.Controls.Add(onlyBitstreamCheck, 0, 1);
            layout.SetColumnSpan(onlyBitstreamCheck, 2);
            Button toolSettings = new NeonButton { Name = "ToolSettings", Text = "下载工具路径", Dock = DockStyle.Right, Width = 180, Margin = new Padding(0), FlatStyle = FlatStyle.Flat, BackColor = SurfaceRaised, ForeColor = Ink };
            toolSettings.Click += delegate { ShowToolSettings(); };
            layout.Controls.Add(toolSettings, 2, 1);
            artifactSummary.Text = "ARTIFACTS  /  下载前校验文件，设置将保存在用户配置中。";
            artifactSummary.Dock = DockStyle.Fill;
            artifactSummary.ForeColor = Muted;
            artifactSummary.Font = new Font("Microsoft YaHei UI", 8f);
            artifactSummary.TextAlign = ContentAlignment.MiddleLeft;
            layout.Controls.Add(artifactSummary, 0, 2);
            layout.SetColumnSpan(artifactSummary, 3);
            panel.Controls.Add(layout);
            return panel;
        }

        private void AddArtifactField(TableLayoutPanel layout, string title, string extension, TextBox textBox, Label meta, int column, Action browse, Color accent)
        {
            NeonPanel field = new NeonPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 8), BackColor = Surface, Margin = new Padding(0, 0, 8, 0) };
            TableLayoutPanel rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0), BackColor = Color.Transparent };
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label label = new Label { Text = title + "  " + extension, Dock = DockStyle.Fill, Margin = new Padding(0), ForeColor = Ink, BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold) };
            TableLayoutPanel picker = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = Color.Transparent };
            picker.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            picker.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
            textBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            textBox.Margin = new Padding(0, 0, 3, 0);
            textBox.BorderStyle = BorderStyle.FixedSingle;
            textBox.BackColor = SurfaceRaised;
            textBox.ForeColor = Ink;
            textBox.Font = new Font("Microsoft YaHei UI", 8.5f);
            Button button = new NeonButton { Text = "选择", Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = SurfaceRaised, ForeColor = Ink };
            button.Click += delegate { browse(); };
            picker.Controls.Add(textBox, 0, 0);
            picker.Controls.Add(button, 1, 0);
            meta.Dock = DockStyle.Fill;
            meta.Margin = new Padding(0);
            meta.AutoEllipsis = true;
            meta.ForeColor = Muted;
            meta.BackColor = Color.Transparent;
            meta.Font = new Font("Microsoft YaHei UI", 7.5f);
            rows.Controls.Add(label, 0, 0);
            rows.Controls.Add(picker, 0, 1);
            rows.Controls.Add(meta, 0, 2);
            field.Controls.Add(rows);
            layout.Controls.Add(field, column, 0);
            textBox.TextChanged += delegate { UpdateArtifactMeta(textBox, meta); };
        }

        private string FindHostRoot()
        {
            string basePath = Path.GetDirectoryName(typeof(MainForm).Assembly.Location);
            DirectoryInfo directory = new DirectoryInfo(basePath);
            for (int depth = 0; directory != null && depth < 6; depth++, directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "scripts", "Download-Host.ps1")) &&
                    File.Exists(Path.Combine(directory.FullName, "artifacts", "trial_r3p2", "tri_r3p2_touch_trial.manifest.json")))
                    return directory.FullName;
            return basePath;
        }

        private void SetDefaultArtifactPaths()
        {
            bool triBundle = File.Exists(Path.Combine(hostRoot, "artifacts", "trial_r3p2", "tri_r3p2_touch_trial.manifest.json"));
            bitstreamBox.Text = Path.Combine(hostRoot, "artifacts", "trial_r3p2", "tri_r3p2_touch_trial.bit");
            firmwareBox.Text = Path.Combine(hostRoot, "artifacts", "trial_r3p2", "tri_r3p2_touch_trial.elf");
            debugConfigBox.Text = Path.Combine(hostRoot, "debug.cfg");
            if (!triBundle && File.Exists(savedBitstream)) bitstreamBox.Text = savedBitstream;
            if (!triBundle && File.Exists(savedFirmware)) firmwareBox.Text = savedFirmware;
            if (!triBundle && File.Exists(savedDebugConfig)) debugConfigBox.Text = savedDebugConfig;
            onlyBitstreamCheck.Checked = false;
            onlyBitstreamCheck.Enabled = false;
            onlyBitstreamCheck.Visible = false;
            onlyBitstreamCheck.Text = "需配套 BIT / ELF / 模型";
        }

        private void UpdateArtifactMeta(TextBox textBox, Label meta)
        {
            string path = textBox.Text.Trim();
            if (string.IsNullOrEmpty(path))
            {
                meta.Text = "未选择文件";
                meta.ForeColor = Muted;
                return;
            }
            if (!File.Exists(path))
            {
                meta.Text = "文件不存在";
                meta.ForeColor = Danger;
                return;
            }
            try
            {
                FileInfo file = new FileInfo(path);
                meta.Text = string.Format("{0}  ·  {1} · {2}", ShortenFileName(file.Name, 34), FormatFileSize(file.Length), file.Extension.ToUpperInvariant());
                meta.ForeColor = Accent;
            }
            catch
            {
                meta.Text = "无法读取文件信息";
                meta.ForeColor = Danger;
            }
        }

        private static string ShortenFileName(string name, int maxLength)
        {
            if (name == null || name.Length <= maxLength) return name;
            return name.Substring(0, Math.Max(1, maxLength - 3)) + "...";
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / 1024d / 1024d).ToString("0.0") + " MB";
            if (bytes >= 1024) return (bytes / 1024d).ToString("0.0") + " KB";
            return bytes + " B";
        }

        private void LoadSettings()
        {
            if (!File.Exists(settingsFile)) return;
            try
            {
                foreach (string line in File.ReadAllLines(settingsFile))
                {
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split);
                    string value = line.Substring(split + 1);
                    if (key == "EfinityHome" && Directory.Exists(value)) efinityHome = value;
                    else if (key == "OpenOcd" && File.Exists(value)) openOcdPath = value;
                    else if (key == "Bitstream") savedBitstream = value;
                    else if (key == "Firmware") savedFirmware = value;
                    else if (key == "DebugConfig") savedDebugConfig = value;
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                string directory = Path.GetDirectoryName(settingsFile);
                Directory.CreateDirectory(directory);
                File.WriteAllLines(settingsFile, new string[] {
                    "EfinityHome=" + efinityHome,
                    "OpenOcd=" + openOcdPath,
                    "Bitstream=" + bitstreamBox.Text,
                    "Firmware=" + firmwareBox.Text,
                    "DebugConfig=" + debugConfigBox.Text
                });
            }
            catch (Exception error) { AppendLog("保存设置失败: " + error.Message); }
        }

        private void BrowseBitstream() { BrowseArtifact(bitstreamBox, "FPGA 位流 (*.bit)|*.bit|所有文件 (*.*)|*.*", "选择 FPGA 位流"); }
        private void BrowseFirmware() { BrowseArtifact(firmwareBox, "主机固件 (*.bin;*.elf)|*.bin;*.elf|所有文件 (*.*)|*.*", "选择主机固件"); }
        private void BrowseDebugConfig() { BrowseArtifact(debugConfigBox, "调试配置 (*.cfg)|*.cfg|所有文件 (*.*)|*.*", "选择调试配置"); }

        private void BrowseArtifact(TextBox target, string filter, string title)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = title;
                dialog.Filter = filter;
                dialog.CheckFileExists = true;
                if (File.Exists(target.Text)) dialog.InitialDirectory = Path.GetDirectoryName(target.Text);
                if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName;
            }
            SaveSettings();
        }

        private void ShowToolSettings()
        {
            using (Form dialog = new Form())
            {
                dialog.Text = "下载工具路径";
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.MinimizeBox = false;
                dialog.MaximizeBox = false;
                dialog.ClientSize = new Size(650, 150);
                TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 3 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                TextBox home = new TextBox { Dock = DockStyle.Fill, Text = efinityHome };
                TextBox openocd = new TextBox { Dock = DockStyle.Fill, Text = openOcdPath };
                layout.Controls.Add(new Label { Text = "Efinity 工具目录", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 0);
                layout.Controls.Add(home, 1, 0);
                Button browseHome = new Button { Text = "选择目录…", Dock = DockStyle.Fill };
                browseHome.Click += delegate
                {
                    using (FolderBrowserDialog picker = new FolderBrowserDialog())
                    {
                        picker.SelectedPath = home.Text;
                        if (picker.ShowDialog(dialog) == DialogResult.OK) home.Text = picker.SelectedPath;
                    }
                };
                layout.Controls.Add(browseHome, 2, 0);
                layout.Controls.Add(new Label { Text = "OpenOCD 程序", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
                layout.Controls.Add(openocd, 1, 1);
                Button browseOpenOcd = new Button { Text = "选择文件…", Dock = DockStyle.Fill };
                browseOpenOcd.Click += delegate
                {
                    using (OpenFileDialog picker = new OpenFileDialog())
                    {
                        picker.Filter = "OpenOCD (openocd.exe)|openocd.exe|程序 (*.exe)|*.exe";
                        picker.FileName = openocd.Text;
                        if (picker.ShowDialog(dialog) == DialogResult.OK) openocd.Text = picker.FileName;
                    }
                };
                layout.Controls.Add(browseOpenOcd, 2, 1);
                Button save = new Button { Text = "保存", DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, Width = 90 };
                save.Click += delegate { efinityHome = home.Text.Trim(); openOcdPath = openocd.Text.Trim(); SaveSettings(); };
                layout.Controls.Add(save, 2, 2);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = save;
                dialog.ShowDialog(this);
            }
        }

        private Control BuildMetrics()
        {
            TableLayoutPanel metrics = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Background,
                Padding = new Padding(24, 12, 24, 8),
                ColumnCount = 4,
                RowCount = 1
            };
            for (int i = 0; i < 4; i++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            metrics.Controls.Add(CreateMetricCard("摄像头输入", captureValue, captureSub, Color.FromArgb(77, 185, 255), 0), 0, 0);
            metrics.Controls.Add(CreateMetricCard("网络处理", processValue, processSub, Color.FromArgb(188, 132, 255), .25), 1, 0);
            metrics.Controls.Add(CreateMetricCard("新结果发布", publishValue, publishSub, Accent, .5), 2, 0);
            metrics.Controls.Add(CreateMetricCard("HDMI 刷新", hdmiValue, hdmiSub, Color.FromArgb(255, 182, 85), .75), 3, 0);
            return metrics;
        }

        private Control CreateMetricCard(string title, Label value, Label sub, Color color, double orbitOffset)
        {
            NeonPanel outer = new NeonPanel { Dock = DockStyle.Fill, BackColor = SurfaceRaised, GlowColor = color, OrbitLight = true, OrbitOffset = orbitOffset, Margin = new Padding(4, 5, 4, 5), Padding = new Padding(14, 10, 14, 8) };
            Panel stripe = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = color };
            Label titleLabel = new Label { Text = title, AutoSize = true, ForeColor = Ink, BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold), Location = new Point(22, 13) };
            value.Text = "--";
            value.AutoSize = false;
            value.Size = new Size(164, 58);
            value.ForeColor = color;
            GlowLabel glowValue = value as GlowLabel;
            if (glowValue != null) glowValue.GlowColor = color;
            value.Font = new Font("Segoe UI", 27f, FontStyle.Bold);
            value.Location = new Point(18, 30);
            value.Tag = color;
            sub.BackColor = Color.Transparent;
            sub.Text = "0 帧";
            sub.AutoSize = true;
            sub.ForeColor = Muted;
            sub.Font = new Font("Microsoft YaHei UI", 8.5f);
            sub.Location = new Point(20, 88);
            outer.Controls.Add(stripe);
            outer.Controls.Add(titleLabel);
            outer.Controls.Add(value);
            outer.Controls.Add(sub);
            return outer;
        }

        private Control BuildWorkspace()
        {
            TableLayoutPanel workspace = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Background,
                Padding = new Padding(24, 4, 24, 10),
                ColumnCount = 3,
                RowCount = 1
            };
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            NeonPanel chartPanel = new NeonPanel { Dock = DockStyle.Fill, BackColor = Surface, GlowColor = Accent, Margin = new Padding(0, 0, 8, 0), Padding = new Padding(14, 10, 14, 10) };
            fpsChart.Dock = DockStyle.Fill;
            chartPanel.Controls.Add(fpsChart);
            workspace.Controls.Add(chartPanel, 0, 0);
            workspace.Controls.Add(BuildControlPanel(), 1, 0);
            workspace.Controls.Add(BuildAgentPanel(), 2, 0);
            return workspace;
        }

        private Control BuildAgentPanel()
        {
            NeonPanel panel = new NeonPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface, GlowColor = Color.FromArgb(188, 132, 255), Margin = new Padding(8, 0, 0, 0), Padding = new Padding(12, 10, 12, 10) };
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Top, Height = 438, ColumnCount = 1, RowCount = 11, BackColor = Color.Transparent };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Label title = new Label { Text = "模型与 AI 控制", Dock = DockStyle.Fill, ForeColor = Ink, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(title, 0, 0);

            serialModeBox.DropDownStyle = ComboBoxStyle.DropDownList;
            serialModeBox.Items.Add("双模型/三模型 ASCII");
            serialModeBox.Items.Add("旧版 Mosaic 帧协议");
            serialModeBox.SelectedIndex = 0;
            serialModeBox.Dock = DockStyle.Fill;
            serialModeBox.BackColor = SurfaceRaised;
            serialModeBox.ForeColor = Ink;
            serialModeBox.FlatStyle = FlatStyle.Flat;
            serialModeBox.Font = new Font("Microsoft YaHei UI", 8f);
            serialModeBox.SelectedIndexChanged += delegate { UpdateAgentAvailability(); };
            layout.Controls.Add(serialModeBox, 0, 1);

            agentInput.Multiline = true;
            agentInput.BorderStyle = BorderStyle.FixedSingle;
            agentInput.BackColor = SurfaceRaised;
            agentInput.ForeColor = Ink;
            agentInput.Font = new Font("Microsoft YaHei UI", 8.5f);
            agentInput.Dock = DockStyle.Fill;
            agentInput.Text = "";
            agentInput.TextChanged += delegate { speechTextVersion++; InvalidateAgentPlanOnInputChange(); };
            layout.Controls.Add(agentInput, 0, 2);

            TableLayoutPanel proposeRow = AgentButtonRow();
            proposeRow.ColumnCount = 3;
            proposeRow.ColumnStyles.Clear();
            for (int column = 0; column < 3; column++) proposeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            StyleCommandButton(agentProposeButton, "模型方案", false, 84);
            StyleCommandButton(agentVoiceButton, "开始语音", false, 84);
            agentProposeButton.Dock = DockStyle.Fill;
            agentVoiceButton.Dock = DockStyle.Fill;
            agentProposeButton.Margin = new Padding(0, 0, 4, 0);
            agentVoiceButton.Margin = new Padding(0, 0, 0, 0);
            agentProposeButton.Click += async delegate { await RouteParameterRequest(agentInput.Text, 1.0f); };
            agentVoiceButton.Click += delegate { ToggleSpeech(); };
            proposeRow.Controls.Add(agentProposeButton, 0, 0);
            proposeRow.Controls.Add(agentVoiceButton, 1, 0);
            Button cloudSettings = new NeonButton();
            StyleCommandButton(cloudSettings, "识别设置", false, 80);
            cloudSettings.Dock = DockStyle.Fill;
            cloudSettings.Click += delegate { StopSpeech(); if (a2AiForm != null) a2AiForm.StopVoiceInput(); if (gridAiForm != null) gridAiForm.StopVoiceInput(); if (inkAiForm != null) inkAiForm.StopVoiceInput(); SpeechServiceSettings.ShowDialog(this); };
            proposeRow.Controls.Add(cloudSettings, 2, 0);
            layout.Controls.Add(proposeRow, 0, 3);

            Panel speechPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Color.Transparent };
            speechStatusLabel.Text = "语音：未开始";
            speechStatusLabel.Dock = DockStyle.Fill;
            speechStatusLabel.ForeColor = Muted;
            speechStatusLabel.Font = new Font("Microsoft YaHei UI", 8f);
            speechStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
            speechLevelBar.Dock = DockStyle.Bottom;
            speechLevelBar.Height = 6;
            speechLevelBar.Maximum = 100;
            speechPanel.Controls.Add(speechStatusLabel);
            speechPanel.Controls.Add(speechLevelBar);
            Button microphoneSettings = new Button { Text = "麦克风设置", Dock = DockStyle.Right, Width = 92, FlatStyle = FlatStyle.Flat, ForeColor = Ink, BackColor = SurfaceRaised };
            microphoneSettings.Click += delegate { StopSpeech(); if (a2AiForm != null) a2AiForm.StopVoiceInput(); if (gridAiForm != null) gridAiForm.StopVoiceInput(); if (inkAiForm != null) inkAiForm.StopVoiceInput(); using (SpeechSettingsForm dialog = new SpeechSettingsForm()) dialog.ShowDialog(this); SetSpeechStatus("输入：" + SpeechSettingsForm.DeviceDescription, Muted); };
            speechPanel.Controls.Add(microphoneSettings);
            layout.Controls.Add(speechPanel, 0, 10);

            TableLayoutPanel executeRow = AgentButtonRow();
            StyleCommandButton(agentConfirmButton, "确认执行", true, 84);
            StyleCommandButton(agentUndoButton, "撤销", false, 84);
            agentConfirmButton.Dock = DockStyle.Fill;
            agentUndoButton.Dock = DockStyle.Fill;
            agentConfirmButton.Margin = new Padding(0, 0, 4, 0);
            agentUndoButton.Margin = new Padding(0, 0, 0, 0);
            agentConfirmButton.Click += delegate { ConfirmAgentPlan(); };
            agentUndoButton.Click += delegate { agentInput.Text = "撤销上一配置"; ProposeAgentPlan(); };
            executeRow.Controls.Add(agentConfirmButton, 0, 0);
            executeRow.Controls.Add(agentUndoButton, 1, 0);
            layout.Controls.Add(executeRow, 0, 5);

            TableLayoutPanel queryRow = AgentButtonRow();
            StyleCommandButton(agentStatusButton, "查询状态", false, 84);
            StyleCommandButton(agentCapabilityButton, "查询能力", false, 84);
            agentStatusButton.Dock = DockStyle.Fill;
            agentCapabilityButton.Dock = DockStyle.Fill;
            agentStatusButton.Margin = new Padding(0, 0, 4, 0);
            agentCapabilityButton.Margin = new Padding(0, 0, 0, 0);
            agentStatusButton.Click += delegate { QueryTriStatus(); };
            agentCapabilityButton.Click += delegate { QueryTriCapabilities(); };
            queryRow.Controls.Add(agentStatusButton, 0, 0);
            queryRow.Controls.Add(agentCapabilityButton, 1, 0);
            layout.Controls.Add(queryRow, 0, 6);

            ConfigureAgentLabel(agentPlanLabel, "方案：等待输入。", 50);
            ConfigureAgentLabel(agentStageLabel, "执行：需要连接板端 ASCII 协议。", 46);
            layout.Controls.Add(agentPlanLabel, 0, 7);
            layout.Controls.Add(agentStageLabel, 0, 8);

            Label boundary = new Label { Text = "板端只接受已验证模型；当前协议没有独立实际上屏确认。", Dock = DockStyle.Fill, ForeColor = Muted, Font = new Font("Microsoft YaHei UI", 7.5f), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(boundary, 0, 9);
            TableLayoutPanel aiRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0), BackColor = Color.Transparent };
            aiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            aiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            aiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.334f));
            Button gridAiButton = new NeonButton { Text = "马赛克风格", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 3, 0) };
            Button inkAiButton = new NeonButton { Text = "水墨风格", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 3, 0) };
            Button a2AiButton = new NeonButton { Text = "漫画风格", Dock = DockStyle.Fill, Margin = new Padding(0) };
            gridAiButton.Click += delegate { OpenGridAi(); };
            inkAiButton.Click += delegate { OpenInkAi(); };
            a2AiButton.Click += delegate { OpenA2Ai(); };
            aiRow.Controls.Add(gridAiButton, 0, 0); aiRow.Controls.Add(inkAiButton, 1, 0); aiRow.Controls.Add(a2AiButton, 2, 0);
            layout.Controls.Add(aiRow, 0, 4);
            panel.Controls.Add(layout);
            agentConfirmButton.Enabled = false;
            agentUndoButton.Enabled = false;
            UpdateAgentAvailability();
            return panel;
        }

        private static TableLayoutPanel AgentButtonRow()
        {
            TableLayoutPanel row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = Color.Transparent };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            return row;
        }

        private static void ConfigureAgentLabel(Label label, string text, int height)
        {
            label.Text = text;
            label.Height = height;
            label.Dock = DockStyle.Fill;
            label.ForeColor = Ink;
            label.BackColor = Color.FromArgb(8, 23, 35);
            label.Padding = new Padding(6, 4, 6, 4);
            label.Font = new Font("Microsoft YaHei UI", 8f);
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
        }

        private Control BuildControlPanel()
        {
            NeonPanel panel = new NeonPanel { Dock = DockStyle.Fill, BackColor = Surface, GlowColor = Accent, Margin = new Padding(8, 0, 0, 0), Padding = new Padding(16, 12, 16, 12) };
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label modeTitle = new Label { Text = "画面模式", AutoSize = true, ForeColor = Ink, Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold), Padding = new Padding(0, 3, 0, 0) };
            layout.Controls.Add(modeTitle, 0, 0);
            TableLayoutPanel segment = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
            segment.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            segment.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            StyleSegmentButton(styleButton, "风格画面");
            StyleSegmentButton(originalButton, "原画 720P");
            styleButton.Click += delegate { SendView(0); };
            originalButton.Click += delegate { SendView(1); };
            segment.Controls.Add(styleButton, 0, 0);
            segment.Controls.Add(originalButton, 1, 0);
            layout.Controls.Add(segment, 0, 1);
            ConfigureInfoLabel(healthLabel);
            ConfigureInfoLabel(sourceLabel);
            ConfigureInfoLabel(queueLabel);
            ConfigureInfoLabel(modelLabel);
            healthLabel.Text = "运行状态  --";
            sourceLabel.Text = "源帧  --";
            queueLabel.Text = "调度计数  --";
            modelLabel.Text = "固件  --";
            ConfigureInfoLabel(viewStatusLabel);
            viewStatusLabel.Text="画面状态  等待连接";
            StyleCommandButton(gestureControlButton, "本地手势控制", false, 128);
            gestureControlButton.Dock = DockStyle.Fill;
            gestureControlButton.Margin = new Padding(0, 0, 0, 2);
            gestureControlButton.Click += delegate { ShowGestureControl(); };
            layout.Controls.Add(gestureControlButton, 0, 2);
            layout.Controls.Add(viewStatusLabel, 0, 3);
            layout.Controls.Add(healthLabel, 0, 4);
            layout.Controls.Add(sourceLabel, 0, 5);
            layout.Controls.Add(queueLabel, 0, 6);
            layout.Controls.Add(modelLabel, 0, 7);
            runtimeLabel.Text = "运行时间  --";
            runtimeLabel.Dock = DockStyle.Bottom;
            runtimeLabel.AutoSize = false;
            runtimeLabel.Height = 48;
            runtimeLabel.Font = new Font("Microsoft YaHei UI", 8f);
            runtimeLabel.TextAlign = ContentAlignment.MiddleLeft;
            runtimeLabel.ForeColor = Muted;
            layout.Controls.Add(runtimeLabel, 0, 8);
            panel.Controls.Add(layout);
            SetViewSelection(0, false);
            return panel;
        }

        private Control BuildLog()
        {
            Panel outer = new Panel { Dock = DockStyle.Fill, BackColor = Background, Padding = new Padding(24, 0, 24, 10) };
            NeonPanel panel = new NeonPanel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(5, 15, 24), GlowColor = Accent, Padding = new Padding(16, 14, 16, 14) };
            logBox.Dock = DockStyle.Fill;
            logBox.ReadOnly = true;
            logBox.BorderStyle = BorderStyle.None;
            logBox.BackColor = panel.BackColor;
            logBox.ForeColor = Color.FromArgb(102, 255, 165);
            logBox.Font = new Font("Consolas", 9f);
            panel.Controls.Add(logBox);
            outer.Controls.Add(panel);
            return outer;
        }

        private Control BuildFooter()
        {
            Label footer = new Label
            {
                Dock = DockStyle.Fill,
                Text = "MOSAIC CONSOLE  v0.9.1  |  TRI640 / 150 MHz  |  VOICE + LOCAL GESTURE",
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(24, 0, 0, 0),
                ForeColor = Muted,
                BackColor = Background,
                Font = new Font("Microsoft YaHei UI", 8f)
            };
            Panel bar = new Panel { Dock = DockStyle.Fill, BackColor = Background };
            motionCheck.Text = "动态效果";
            motionCheck.Checked = true;
            motionCheck.ForeColor = Muted;
            motionCheck.Dock = DockStyle.Right;
            motionCheck.Width = 118;
            motionCheck.CheckedChanged += delegate { UpdateAnimationPlayback(); };
            bar.Controls.Add(footer);
            bar.Controls.Add(motionCheck);
            return bar;
        }

        private static void StyleCommandButton(Button button, string text, bool primary, int width)
        {
            button.Text = text;
            button.Width = width;
            button.Height = 34;
            button.Margin = new Padding(0, 3, 7, 0);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(23, 181, 177) : Color.FromArgb(19, 58, 76);
            button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(13, 151, 151) : Color.FromArgb(22, 72, 89);
            button.BackColor = primary ? Accent : SurfaceRaised;
            button.ForeColor = primary ? Color.White : Ink;
            button.Cursor = Cursors.Hand;
            button.Font = new Font("Microsoft YaHei UI", 9f, primary ? FontStyle.Bold : FontStyle.Regular);
        }

        private static void StyleSegmentButton(Button button, string text)
        {
            button.Text = text;
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(0, 0, 4, 0);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(19, 58, 76);
            button.Cursor = Cursors.Hand;
            button.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        }

        private static void ConfigureInfoLabel(Label label)
        {
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.AutoEllipsis = true;
            label.ForeColor = Muted;
            label.Font = new Font("Microsoft YaHei UI", 9f);
        }

        private void RefreshPorts()
        {
            string previous = portBox.SelectedItem as string;
            string[] ports = SerialPort.GetPortNames().OrderBy(ComPortNumber).ToArray();
            portBox.Items.Clear();
            portBox.Items.AddRange(ports);
            if (previous != null && ports.Contains(previous)) portBox.SelectedItem = previous;
            else if (ports.Length > 0) portBox.SelectedIndex = 0;
            connectButton.Enabled = ports.Length > 0 && !downloading && !probing;
            autoDetectButton.Enabled = ports.Length > 0 && !downloading && !probing;
            AppendLog(ports.Length == 0 ? "未发现串口。" : "发现串口: " + string.Join(", ", ports));
        }

        private static int ComPortNumber(string name)
        {
            string digits = new string(name.Where(Char.IsDigit).ToArray());
            int value;
            return Int32.TryParse(digits, out value) ? value : Int32.MaxValue;
        }

        private void StartAutoDetect()
        {
            if (probing || downloading) return;
            if (serial != null && serial.IsOpen) DisconnectSerial();
            RefreshPorts();
            string preferred = portBox.SelectedItem as string;
            string[] ports = SerialPort.GetPortNames()
                .OrderBy(delegate(string name) { return name == preferred ? 0 : 1; })
                .ThenBy(ComPortNumber).ToArray();
            if (ports.Length == 0)
            {
                SetConnectionState("未发现串口", Danger, Color.FromArgb(250, 226, 223));
                return;
            }
            probing = true;
            ((NeonButton)autoDetectButton).Busy = true;
            autoDetectButton.Enabled = false;
            connectButton.Enabled = false;
            downloadButton.Enabled = false;
            SetConnectionState("识别 UART", Warning, Color.FromArgb(251, 241, 220));
            bool triProtocol = serialModeBox.SelectedIndex == 0;
            AppendLog(triProtocol ? "正在逐个串口查询三模型 Flash 状态…" : "正在逐个串口发送 Mosaic 协议探测帧…");
            Thread worker = new Thread(delegate()
            {
                string found = null;
                foreach (string candidate in ports)
                {
                    if (TryProbePort(candidate, triProtocol)) { found = candidate; break; }
                }
                BeginInvoke(new Action(delegate
                {
                    probing = false;
                    ((NeonButton)autoDetectButton).Busy = false;
                    autoDetectButton.Invalidate();
                    downloadButton.Enabled = true;
                    autoDetectButton.Enabled = ports.Length > 0;
                    connectButton.Enabled = ports.Length > 0;
                    if (found == null)
                    {
                        AppendLog(triProtocol ? "没有串口返回三模型协议 2 的 STATUS。" : "没有串口返回 Mosaic UART 协议帧。");
                        SetConnectionState("无设备响应", Danger, Color.FromArgb(250, 226, 223));
                        return;
                    }
                    portBox.SelectedItem = found;
                    AppendLog("识别到设备 UART: " + found + "，正在建立实时连接。");
                    ConnectSerial();
                }));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private bool TryProbePort(string portName, bool triProtocol)
        {
            try
            {
                using (SerialPort probe = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One))
                {
                    probe.Handshake = Handshake.None;
                    probe.ReadTimeout = 50;
                    probe.WriteTimeout = 500;
                    probe.Open();
                    probe.DiscardInBuffer();
                    FrameParser probeParser = new FrameParser();
                    TriModelLineBuffer lineParser = new TriModelLineBuffer();
                    if (triProtocol) probe.Write("s");
                    else
                    {
                        byte probeSequence = 0;
                        byte[] info = HostProtocol.Encode(HostProtocol.GetInfo, probeSequence++, null);
                        byte[] status = HostProtocol.Encode(HostProtocol.GetStatus, probeSequence++, null);
                        probe.Write(info, 0, info.Length);
                        probe.Write(status, 0, status.Length);
                    }
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(900);
                    while (DateTime.UtcNow < deadline)
                    {
                        int available = probe.BytesToRead;
                        if (available > 0)
                        {
                            byte[] buffer = new byte[available];
                            int read = probe.Read(buffer, 0, buffer.Length);
                            if (read != buffer.Length) Array.Resize(ref buffer, read);
                            if (triProtocol)
                            {
                                foreach (string line in lineParser.Feed(buffer))
                                {
                                    TriModelLineEvent parsed = TriModelLineParser.Parse(line);
                                    if (parsed != null && parsed.Kind == TriModelLineKind.Status && parsed.Status != null && parsed.Status.Model >= 0) return true;
                                }
                                continue;
                            }
                            foreach (ProtocolFrame frame in probeParser.Feed(buffer))
                            {
                                if (frame.Type == HostProtocol.Info)
                                {
                                    DeviceInfo device = DeviceInfo.Parse(frame.Payload);
                                    if (device != null && device.FirmwareMagic == 0x4C315D13) return true;
                                }
                                else if (frame.Type == HostProtocol.Status && DeviceStatus.Parse(frame.Payload) != null)
                                    return true;
                            }
                        }
                        Thread.Sleep(25);
                    }
                }
            }
            catch { }
            return false;
        }

        private void ToggleSerial()
        {
            if (serial != null && serial.IsOpen) DisconnectSerial();
            else ConnectSerial();
        }

        private void ConnectSerial()
        {
            string port = portBox.SelectedItem as string;
            if (string.IsNullOrEmpty(port)) return;
            try
            {
                serial = new SerialPort(port, 115200, Parity.None, 8, StopBits.One);
                parser = new FrameParser();
                triLineBuffer.Clear();
                serialUsesTriProtocol = serialModeBox.SelectedIndex == 0;
                ResetMetrics(serialUsesTriProtocol ? "等待板端遥测" : "等待设备遥测");
                serial.Handshake = Handshake.None;
                serial.ReadTimeout = 500;
                serial.WriteTimeout = 500;
                serial.DataReceived += SerialDataReceived;
                serial.Open();
                serialModeBox.Enabled = false;
                connectButton.Text = "断开串口";
                SetConnectionState(serialUsesTriProtocol ? "等待板端状态" : "等待遥测", Warning, Color.FromArgb(251, 241, 220));
                serialOpenedAt = DateTime.Now;
                lastFrameAt = DateTime.MinValue;
                noResponseLogged = false;
                AppendLog("已打开 " + port + " @ 115200。");
                if (serialUsesTriProtocol)
                {
                    AppendLog("已打开 " + port + " @ 115200 8N1 · ASCII 协议，正在查询板端能力。");
                    SendTriByte('h');
                    SendTriByte('s');
                }
                else
                {
                    AppendLog("已打开 " + port + " @ 115200 · 旧版 Mosaic 帧协议。");
                    SendCommand(HostProtocol.GetInfo, null);
                    SendCommand(HostProtocol.GetStatus, null);
                }
            }
            catch (Exception error)
            {
                AppendLog("串口连接失败: " + error.Message);
                DisconnectSerial();
            }
        }

        private void DisconnectSerial()
        {
            StopGesture();
            lock (serialLock)
            {
                if (serial != null)
                {
                    try { serial.DataReceived -= SerialDataReceived; if (serial.IsOpen) serial.Close(); }
                    catch { }
                    serial.Dispose();
                    serial = null;
                }
            }
            lastFrameAt = DateTime.MinValue;
            serialOpenedAt = DateTime.MinValue;
            noResponseLogged = false;
            connectButton.Text = "连接串口";
            styleButton.Enabled = false;
            originalButton.Enabled = false;
            serialModeBox.Enabled = true;
            serialUsesTriProtocol = false;
            triStatus = null;
            ResetGridConnection();
            ResetMetrics("未连接");
            lastTriStatusAt = DateTime.MinValue;
            triCurrentModel = -1;
            triPreviousModel = -1;
            agentPendingModel = -1;
            agentRequestedModel = -1;
            agentModelBeforeCommand = -1;
            agentEpochBeforeCommand = -1;
            agentAwaitingDeploy = false;
            agentCommandSentAt = DateTime.MinValue;
            agentDisplayEvidencePending = false;
            triAwaitingDisplayBaseline = false;
            agentStageLabel.Text = "执行：未连接。";
            UpdateAgentAvailability();
            SetConnectionState("未连接", Color.FromArgb(255, 101, 91), Color.FromArgb(37, 28, 37));
        }

        private void SerialDataReceived(object sender, SerialDataReceivedEventArgs args)
        {
            try
            {
                byte[] data;
                lock (serialLock)
                {
                    if (serial == null || !serial.IsOpen) return;
                    int count = serial.BytesToRead;
                    if (count <= 0) return;
                    data = new byte[count];
                    int read = serial.Read(data, 0, data.Length);
                    if (read != data.Length) Array.Resize(ref data, read);
                }
                if (serialUsesTriProtocol)
                {
                    foreach (string line in triLineBuffer.Feed(data)) BeginInvoke(new Action<string>(HandleTriLine), line);
                }
                else
                {
                    foreach (ProtocolFrame frame in parser.Feed(data)) BeginInvoke(new Action<ProtocolFrame>(HandleFrame), frame);
                }
            }
            catch (Exception error)
            {
                BeginInvoke(new Action<string>(AppendLog), "串口读取失败: " + error.Message);
            }
        }

        private void SendCommand(byte type, byte[] payload)
        {
            lock (serialLock)
            {
                if (serial == null || !serial.IsOpen) return;
                byte[] frame = HostProtocol.Encode(type, sequence++, payload);
                serial.Write(frame, 0, frame.Length);
            }
        }

        private void SendTriByte(char command)
        {
            triCommandWriter(command);
            if(command=='s'||command=='S'||command=='?')lastTriStatusQueryAt=DateTime.Now;
        }

        private void WriteTriByteToSerial(char command)
        {
            lock (serialLock)
            {
                if (serial == null || !serial.IsOpen || !serialUsesTriProtocol) return;
                serial.Write(new[] { (byte)command }, 0, 1);
                lastTriStatusQueryAt = command == 's' || command == 'S' || command == '?' ? DateTime.Now : lastTriStatusQueryAt;
            }
        }

        private bool TriSerialReady()
        {
            return triConnectionProbe();
        }

        private void UpdateAgentAvailability()
        {
            bool connected = TriSerialReady();
            agentProposeButton.Enabled = true;
            agentStatusButton.Enabled = connected;
            agentCapabilityButton.Enabled = connected;
            bool freshStatus = lastTriStatusAt != DateTime.MinValue && (DateTime.Now - lastTriStatusAt).TotalSeconds <= 2.5;
            agentConfirmButton.Enabled = agentPendingView>=0 ? CanSwitchPreview : connected && freshStatus && agentPendingModel >= 0 && agentPlanModel >= 0 && !triStatusIsBusy()
                && (!triPreviewCapable || (PreviewFresh && !triPreview.Switching && pendingView<0));
            agentUndoButton.Enabled = connected && freshStatus && triPreviousModel >= 0 && !triStatusIsBusy();
            if (!connected && serialModeBox.SelectedIndex != 0)
                agentStageLabel.Text = "执行：请选择三模型 Flash ASCII 协议。";
            UpdatePreviewControls();
        }

        private async void ToggleSpeech()
        {
            if (cloudSpeech != null)
            {
                if (cloudSpeech.Decoding) { StopSpeech(); SetSpeechStatus("本次识别已取消。", Muted); }
                else { cloudSpeech.FinishRecording(); agentVoiceButton.Text = "正在转写"; }
                return;
            }
            if (gridAiForm != null) gridAiForm.StopVoiceInput();
            if (inkAiForm != null) inkAiForm.StopVoiceInput();
            if (a2AiForm != null) a2AiForm.StopVoiceInput();
            CloudVoiceSession session = null;
            try
            {
                StopSpeech();
                SpeechServiceSettings config = CloudVoiceSession.Configure(this);
                if (config == null) { SetSpeechStatus("未配置识别服务，可继续键盘输入。", Muted); return; }
                InvalidateAgentPlanOnInputChange();
                int ticket = speechDecodeTicket, inputVersion = speechTextVersion;
                session = new CloudVoiceSession(config); cloudSpeech = session; speechActive = true;
                agentVoiceButton.Text = "停止并转写";
                SetSpeechStatus("录音中，最长12秒；再点停止并转写。", Accent);
                DecodedSpeech decoded = await session.RunAsync();
                AcceptCloudTranscriptIfCurrent(decoded.Text, ticket, inputVersion);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!IsDisposed && Object.ReferenceEquals(cloudSpeech, session)) SetSpeechStatus(error.Message, Warning); }
            finally
            {
                if (session != null) session.Dispose();
                if (!IsDisposed && Object.ReferenceEquals(cloudSpeech, session))
                { cloudSpeech = null; speechActive = false; agentVoiceButton.Text = "开始语音"; }
            }
        }

        internal void AcceptCloudTranscript(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new InvalidDataException("未收到有效转写文本。");
            StopSpeech(); InvalidateAgentPlanOnInputChange(); agentInput.Text = text;
            AppendLog("百炼语音转写已填入；录音未保存，请核对后生成方案。");
            SetSpeechStatus("转写完成，请核对后点“模型方案”。", Accent);
        }

        internal bool AcceptCloudTranscriptIfCurrent(string text, int ticket, int inputVersion)
        {
            if (IsDisposed || Disposing || ticket != speechDecodeTicket) return false;
            if (speechTextVersion != inputVersion) { SetSpeechStatus("输入已改变，本次转写未填入。", Warning); return false; }
            AcceptCloudTranscript(text); return true;
        }

        private void SetSpeechStatus(string text, Color color)
        {
            speechStatusLabel.Text = text;
            speechStatusLabel.ForeColor = color;
        }

        private void UpdateSpeechMeter()
        {
            speechLevelBar.Value = cloudSpeech != null ? cloudSpeech.Level : 0;
            if (cloudSpeech != null)
            {
                agentVoiceButton.Text = cloudSpeech.Decoding ? "取消识别" : "停止并转写";
                SetSpeechStatus(cloudSpeech.Decoding ? "百炼中文转写中…" : "录音 " + cloudSpeech.Seconds.ToString("F1") + "s / 12s", Accent);
            }
        }

        private void QueueSpeechUpdate(object source, Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (!IsDisposed && !Disposing && speechActive && Object.ReferenceEquals(source, speechEngine)) action();
                }));
            }
            catch (InvalidOperationException) { }
        }

        private void SpeechEngineAudioLevelUpdated(object sender, AudioLevelUpdatedEventArgs args)
        {
            if (!speechActive || !Object.ReferenceEquals(sender, speechEngine)) return;
            Interlocked.Exchange(ref speechAudioLevel, args.AudioLevel);
            if (args.AudioLevel > speechPeakLevel) Interlocked.Exchange(ref speechPeakLevel, args.AudioLevel);
        }

        private void SpeechEngineSpeechDetected(object sender, SpeechDetectedEventArgs args)
        {
            QueueSpeechUpdate(sender, delegate { SetSpeechStatus("语音：已检测到声音，正在识别。", Accent); });
        }

        private void SpeechEngineSpeechRejected(object sender, SpeechRecognitionRejectedEventArgs args)
        {
            if (LocalSpeechDecoder.Available) { ProcessNeuralSpeech(sender, args.Result, true); return; }
            QueueSpeechUpdate(sender, delegate
            {
                speechResultReceived = true;
                InvalidateAgentPlanOnInputChange();
                SetSpeechStatus("语音：听到了声音，但没有辨认清楚，请重试。", Warning);
                AppendLog("语音未识别成功；本次未生成方案。");
            });
        }

        private void StopSpeech()
        {
            speechDecodeTicket++; speechDecoding = false;
            if (cloudSpeech != null) { cloudSpeech.Dispose(); cloudSpeech = null; }
            if (localSpeech != null) { localSpeech.Dispose(); localSpeech = null; }
            if (speechMicrophone != null) { speechMicrophone.Dispose(); speechMicrophone = null; }
            speechActive = false;
            SpeechRecognitionEngine engine = speechEngine;
            speechEngine = null;
            if (engine != null)
            {
                engine.SpeechRecognized -= SpeechEngineSpeechRecognized;
                engine.SpeechRecognitionRejected -= SpeechEngineSpeechRejected;
                engine.SpeechDetected -= SpeechEngineSpeechDetected;
                engine.AudioLevelUpdated -= SpeechEngineAudioLevelUpdated;
                engine.RecognizeCompleted -= SpeechEngineRecognizeCompleted;
                try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
                engine.Dispose();
            }
            speechAudioLevel = 0;
            if (!speechLevelBar.IsDisposed) speechLevelBar.Value = 0;
            if (agentVoiceButton != null) agentVoiceButton.Text = "开始语音";
        }

        private void SpeechEngineSpeechRecognized(object sender, SpeechRecognizedEventArgs args)
        {
            if (args == null || args.Result == null) return;
            if (LocalSpeechDecoder.Available) { ProcessNeuralSpeech(sender, args.Result, false); return; }
            string text = args.Result.Text;
            float confidence = args.Result.Confidence;
            QueueSpeechUpdate(sender, delegate { AcceptSpeechResult(text, confidence); });
        }

        private void ProcessNeuralSpeech(object sender, RecognitionResult result, bool rejected)
        {
            if (!Object.ReferenceEquals(sender, speechEngine)) return;
            CapturedSpeech capture;
            try { capture = CapturedSpeech.FromResult(result, rejected); }
            catch (Exception error) { QueueSpeechUpdate(sender, delegate { StopSpeech(); SetSpeechStatus(error.Message, Warning); }); return; }
            QueueSpeechUpdate(sender, async delegate {
                int inputVersion = speechTextAtStart;
                speechResultReceived = true; StopSpeech();
                if (inputVersion != speechTextVersion) { SetSpeechStatus("输入已改变，本次语音未提交。", Warning); return; }
                int ticket = speechDecodeTicket;
                speechDecoding = true; agentVoiceButton.Text = "取消识别"; SetSpeechStatus("SenseVoice 正在本地识别整句…", Accent);
                try {
                    DecodedSpeech decoded = await LocalSpeechDecoder.DecodeAsync(capture);
                    if (IsDisposed || Disposing || ticket != speechDecodeTicket) return;
                    speechDecoding = false;
                    if (speechTextVersion != inputVersion) { SetSpeechStatus("输入已改变，本次语音未提交。", Warning); return; }
                    if (!decoded.Usable) { SetSpeechStatus("未识别到有效文字，请检查麦克风。", Warning); return; }
                    if (decoded.RawText != null && decoded.RawText != decoded.Text) AppendLog("画风术语校正；识别原文：" + decoded.RawText + "；使用：" + decoded.Text);
                    await AcceptSpeechText(decoded.Text, Single.NaN, true);
                } catch (Exception error) { if (!IsDisposed && ticket == speechDecodeTicket) SetSpeechStatus(error.Message, Warning); }
                finally { if (!IsDisposed && ticket == speechDecodeTicket) { speechDecoding = false; agentVoiceButton.Text = "开始语音"; } }
            });
        }

        private async void AcceptSpeechResult(string text, float confidence)
        { await AcceptSpeechText(text, confidence, false); }

        private async Task AcceptSpeechText(string text, float confidence, bool neural)
        {
            speechResultReceived = true;
            InvalidateAgentPlanOnInputChange();
            agentInput.Text = text ?? String.Empty;
            AppendLog(neural ? "SenseVoice 识别：" + text : String.Format("语音识别：{0}（置信度 {1:P0}）", text, confidence));
            if (String.IsNullOrWhiteSpace(text) || (!neural && (Single.IsNaN(confidence) || Single.IsInfinity(confidence) || confidence < SpeechInput.ProposalConfidence)))
            {
                SetSpeechStatus("语音：结果不确定，请核对文字后生成方案。", Warning);
                return;
            }
            SetSpeechStatus("语音：已识别，文字已填入。", Accent);
            await RouteParameterRequest(text, confidence, neural);
        }

        internal static int ResolveParameterTarget(string text, int currentModel)
        {
            text = (text ?? String.Empty).ToLowerInvariant();
            bool parameter = new[] { "参数", "亮", "暗", "配色", "颜色", "轮廓", "对比", "色调", "冷", "暖", "黑白", "蓝金", "颗粒", "粗", "细", "浓", "淡", "层次", "柔和", "调", "设置", "格子", "乘", "×" }.Any(text.Contains);
            if (!parameter) return -1;
            bool a2 = text.Contains("a2") || text.Contains("漫画") || text.Contains("卡通") || text.Contains("版画");
            bool ink = text.Contains("水墨") || text.Contains("墨");
            bool grid = text.Contains("网格") || text.Contains("格子") || text.Contains("马赛克") || text.Contains("乘四十") || text.Contains("乘二十") || text.Contains("乘八十");
            int count = (a2 ? 1 : 0) + (ink ? 1 : 0) + (grid ? 1 : 0);
            if (count > 1) return -2;
            if (a2) return 2;
            if (ink) return 0;
            if (grid) return 1;
            return currentModel >= 0 && currentModel <= 2 ? currentModel : -2;
        }

        private async Task RouteParameterRequest(string text, float confidence, bool neural = false)
        {
            TriAgentIntent viewIntent=TriAgentInterpreter.Interpret(text,triPreviousModel);
            if(viewIntent.Kind==TriAgentIntentKind.SelectView) { ProposeAgentPlan();return; }
            int target = ResolveParameterTarget(text, triCurrentModel);
            if (target == -2) {
                agentPlanLabel.Text = "请明确要调水墨、网格还是 漫画风格；涉及多个模型时请分开描述。";
                return;
            }
            if (target == 2)
            {
                OpenA2Ai(); agentPlanLabel.Text = "方案：需求已交给 DeepSeek 漫画风格 参数窗口。";
                if (neural) await a2AiForm.SubmitDecodedVoice(new DecodedSpeech { Text = text, Engine = "SenseVoice", Usable = true });
                else await a2AiForm.SubmitVoice(text, confidence);
            }
            else if (target == 1)
            {
                OpenGridAi();
                agentPlanLabel.Text = "方案：需求已交给 DeepSeek；按网格窗口的自动应用开关执行。";
                if (neural) await gridAiForm.SubmitDecodedVoice(new DecodedSpeech { Text = text, Engine = "SenseVoice", Usable = true });
                else await gridAiForm.SubmitVoice(text, confidence);
            }
            else if (target == 0)
            {
                OpenInkAi();agentPlanLabel.Text = "方案：需求已交给 DeepSeek 水墨调色。";
                if (neural) await inkAiForm.SubmitDecodedVoice(new DecodedSpeech { Text = text, Engine = "SenseVoice", Usable = true });
                else await inkAiForm.SubmitVoice(text, confidence);
            }
            else ProposeAgentPlan();
        }

        private void SpeechEngineRecognizeCompleted(object sender, RecognizeCompletedEventArgs args)
        {
            QueueSpeechUpdate(sender, delegate
            {
                if (args.Error != null)
                {
                    SetSpeechStatus("语音：识别中断，请查看日志。", Danger);
                    AppendLog("语音识别错误：" + args.Error.Message);
                }
                else if (!speechResultReceived)
                {
                    SetSpeechStatus(speechPeakLevel < 2 ? "语音：未检测到音量，请检查默认麦克风。" : "语音：没有识别到完整句子，请再试一次。", Warning);
                    AppendLog("本次未获得识别结果；音量峰值 " + speechPeakLevel + "/100。");
                }
                StopSpeech();
            });
        }

        private bool triStatusIsBusy()
        {
            return triStatus != null && triStatus.IsSwitching;
        }

        private void InvalidateAgentPlanOnInputChange()
        {
            gesturePlanPending = false;
            if (agentPendingModel < 0 && agentPlanModel < 0 && agentPendingView<0) return;
            agentPendingView=-1;
            agentPendingModel = -1;
            agentPlanModel = -1;
            agentPlanLabel.Text = "方案：输入已改变，请重新生成方案。";
            agentStageLabel.Text = "执行：旧方案已作废，未发送命令。";
            UpdateAgentAvailability();
        }

        private void ProposeAgentPlan()
        {
            TriAgentIntent intent = TriAgentInterpreter.Interpret(agentInput.Text, triPreviousModel);
            agentPendingModel = -1;
            agentPlanModel = -1;
            agentPendingView = -1;
            agentPlanLabel.ForeColor = Ink;
            if (intent.Kind == TriAgentIntentKind.Unknown)
            {
                agentPlanLabel.Text = "方案：" + intent.Explanation;
                agentStageLabel.Text = "执行：等待可识别的已验证操作。";
                UpdateAgentAvailability();
                return;
            }
            if(intent.Kind==TriAgentIntentKind.SelectView)
            {
                agentPendingView=intent.ViewMode;
                agentPlanExpectedModel=triCurrentModel;agentPlanExpectedEpoch=triStatus==null?-1:triStatus.Epoch;
                agentPlanLabel.Text="方案："+intent.Explanation;
                agentStageLabel.Text=triPreviewCapable?"执行：确认后切换画面。":"执行：等待板端原画切换能力回报。";
                UpdateAgentAvailability();return;
            }
            if (intent.Kind == TriAgentIntentKind.QueryStatus)
            {
                agentPlanLabel.Text = "方案：读取板端当前模型、epoch、状态和帧计数。";
                agentStageLabel.Text = TriSerialReady() ? "执行：正在查询状态。" : "执行：请先连接三模型 Flash ASCII 协议。";
                if (TriSerialReady()) QueryTriStatus();
                UpdateAgentAvailability();
                return;
            }
            if (intent.Kind == TriAgentIntentKind.QueryCapabilities)
            {
                agentPlanLabel.Text = "方案：读取协议 2 帮助和当前可用模型入口。";
                agentStageLabel.Text = TriSerialReady() ? "执行：正在查询板端能力。" : "执行：请先连接三模型 Flash ASCII 协议。";
                if (TriSerialReady()) QueryTriCapabilities();
                UpdateAgentAvailability();
                return;
            }

            agentPlanModel = intent.Model;
            agentPendingModel = intent.Model;
            agentPlanExpectedModel = triCurrentModel;
            agentPlanExpectedEpoch = triStatus == null ? -1 : triStatus.Epoch;
            string modelName = TriAgentInterpreter.ModelName(intent.Model);
            agentPlanLabel.Text = "方案：" + (intent.Kind == TriAgentIntentKind.Undo ? "恢复上一配置为" : "切换到") + modelName + "。";
            agentStageLabel.Text = TriSerialReady() ? "执行：等待用户确认；确认后才发送模型命令。" : "执行：方案已生成，连接三模型协议后才能执行。";
            AppendLog("Agent 方案已生成：" + agentPlanLabel.Text.Substring(3));
            UpdateAgentAvailability();
        }

        private void ConfirmAgentPlan()
        {
            gesturePlanPending = false;
            if(agentPendingView>=0) { ConfirmViewPlan();return; }
            if (gridAiForm != null && gridAiForm.Executing) { agentStageLabel.Text = "执行：网格参数正在部署，请等待反馈。"; return; }
            if (inkAiForm != null && inkAiForm.Executing) { agentStageLabel.Text = "执行：水墨曲线正在部署，请等待反馈。"; return; }
            if (a2AiForm != null && a2AiForm.Executing) { agentStageLabel.Text = "执行：漫画参数正在部署，请等待反馈。"; return; }
            if (agentPendingModel == 2 && !a2ModelCapable) { agentPendingModel = -1; agentPlanModel = -1; agentStageLabel.Text = "执行：板端 HELP 未声明模型 2=漫画风格。"; UpdateAgentAvailability(); return; }
            if (!TriSerialReady() || agentPendingModel < 0) return;
            if (lastTriStatusAt == DateTime.MinValue || (DateTime.Now - lastTriStatusAt).TotalSeconds > 2.5)
            {
                agentPendingModel = -1;
                agentPlanModel = -1;
                agentPlanLabel.Text = "方案：板端状态已过期，请重新查询并生成方案。";
                agentStageLabel.Text = "执行：旧方案已作废，未发送命令。";
                QueryTriStatus();
                UpdateAgentAvailability();
                return;
            }
            if (triStatusIsBusy())
            {
                agentStageLabel.Text = "执行：板端正在切换，等待 STATUS state=2 结束。";
                AppendLog("Agent 未发送重复命令：板端当前处于 SWITCHING。");
                return;
            }
            if(triPreviewCapable && !CanSwitchPreview)
            {agentStageLabel.Text="执行：画面正在切换或回报过期，请稍后重新查询。";UpdateAgentAvailability();return;}
            if (triStatus == null || triCurrentModel != agentPlanExpectedModel || triStatus.Epoch != agentPlanExpectedEpoch)
            {
                agentPendingModel = -1;
                agentPlanModel = -1;
                agentPlanLabel.Text = "方案：板端状态已变化，请重新查询并生成方案。";
                agentStageLabel.Text = "执行：旧方案已作废，未发送命令。";
                QueryTriStatus();
                UpdateAgentAvailability();
                return;
            }
            if (triCurrentModel == agentPendingModel)
            {
                if(triPreviewCapable && triPreview.Shown==1) { if(WritePreviewRequest(0))agentStageLabel.Text="执行：正在从原画恢复当前风格。"; }
                else agentStageLabel.Text = "执行：目标模型已经是当前模型。";
                agentPendingModel = -1;
                UpdateAgentAvailability();
                return;
            }
            agentStageLabel.Text = "执行：已发送，等待板端 ACK。";
            agentPlanExpectedModel = agentPendingModel;
            agentPlanExpectedEpoch = triStatus == null ? -1 : triStatus.Epoch;
            agentRequestedModel = agentPendingModel;
            agentModelBeforeCommand = triCurrentModel;
            agentEpochBeforeCommand = triStatus == null ? -1 : triStatus.Epoch;
            agentAwaitingDeploy = true;
            triHasDeployBaseline = false;
            triAwaitingDisplayBaseline = false;
            agentDisplayEvidencePending = true;
            agentCommandSentAt = DateTime.Now;
            try { SendTriByte((char)('0' + agentPendingModel)); }
            catch (Exception error)
            {
                agentAwaitingDeploy = false;
                agentDisplayEvidencePending = false;
                agentCommandSentAt = DateTime.MinValue;
                agentStageLabel.Text = "执行：串口发送失败，未能确认命令是否到达。";
                AppendLog("Agent 命令发送失败: " + error.Message);
                UpdateAgentAvailability();
                return;
            }
            if(triPreviewCapable && triPreview.Shown==1)WritePreviewRequest(0);
            AppendLog("Agent 已确认并发送模型命令：" + agentPendingModel + "（" + TriAgentInterpreter.ModelName(agentPendingModel) + "）。");
            agentPendingModel = -1;
            UpdateAgentAvailability();
        }

        private void QueryTriStatus()
        {
            if (!TriSerialReady())
            {
                agentStageLabel.Text = "执行：请先连接三模型 Flash ASCII 协议。";
                return;
            }
            SendTriByte('s');
            agentStageLabel.Text = "执行：已请求 STATUS。";
        }

        private void QueryTriCapabilities()
        {
            if (!TriSerialReady())
            {
                agentStageLabel.Text = "执行：请先连接三模型 Flash ASCII 协议。";
                return;
            }
            SendTriByte('h');
            agentStageLabel.Text = "执行：已请求板端 HELP。";
        }

        private void HandleTriLine(string line)
        {
            if(line.StartsWith("PREVIEW ",StringComparison.Ordinal)) { ReceivePreviewLine(line);return; }
            if (line.StartsWith("METRIC ", StringComparison.Ordinal))
            {
                TriModelMetrics metrics = TriModelMetrics.Parse(line);
                if (metrics == null) { AppendLog("[遥测] 无效数据，未更新仪表。"); return; }
                lastMetricsAt = DateTime.Now;
                lastFrameAt = DateTime.Now;
                noResponseLogged = false;
                UpdateStatus(metrics.Status, true, metrics.Seconds);
                return;
            }
            ReceiveGridLine(line);
            lastFrameAt = DateTime.Now;
            noResponseLogged = false;
            TriModelLineEvent parsed = TriModelLineParser.Parse(line);
            if (parsed == null) return;
            AppendLog("[板端] " + parsed.Raw);
            if (parsed.Kind == TriModelLineKind.Status && parsed.Status != null)
            {
                lastTriStatusAt = DateTime.Now;
                triStatus = parsed.Status;
                if (parsed.Status.Model >= 0)
                {
                    if (triCurrentModel >= 0 && parsed.Status.Model != triCurrentModel)
                    {
                        if (agentAwaitingDeploy && parsed.Status.Model == agentRequestedModel && parsed.Status.Epoch > agentEpochBeforeCommand)
                        {
                            triPreviousModel = agentModelBeforeCommand;
                            agentAwaitingDeploy = false;
                            triAwaitingDisplayBaseline = true;
                            agentPlanExpectedEpoch = parsed.Status.Epoch;
                            agentCommandSentAt = DateTime.MinValue;
                        }
                        else if (!agentAwaitingDeploy) triPreviousModel = triCurrentModel;
                    }
                    triCurrentModel = parsed.Status.Model;
                    modelLabel.Text = string.Format("板端  {0}  /  epoch {1}", TriAgentInterpreter.ModelName(triCurrentModel), parsed.Status.Epoch);
                }
                UpdateTriAgentFromStatus(parsed.Status);
                return;
            }
            if (parsed.Kind == TriModelLineKind.Ready)
            {
                ResetMetrics("等待板端遥测");
                triCurrentModel = parsed.Model;
                triStatus = triStatus ?? new TriModelStatus();
                triStatus.Model = parsed.Model;
                triStatus.Epoch = parsed.Epoch;
                modelLabel.Text = string.Format("板端  {0}  /  epoch {1}", TriAgentInterpreter.ModelName(parsed.Model), parsed.Epoch);
                SetConnectionState("板端已连接", Accent, AccentSoft);
                agentStageLabel.Text = "执行：板端已就绪，可提出方案。";
                UpdateAgentAvailability();
                return;
            }
            if (parsed.Kind == TriModelLineKind.Ack)
            {
                if (agentAwaitingDeploy && parsed.Model == agentRequestedModel)
                    agentStageLabel.Text = "执行：板端已接收请求，等待配置生效。";
                return;
            }
            if (parsed.Kind == TriModelLineKind.KeyAck)
            {
                AppendLog("板端实体按键请求切换到 " + TriAgentInterpreter.ModelName(parsed.Model) + "；正在等待部署状态。");
                return;
            }
            if (parsed.Kind == TriModelLineKind.Deployed)
            {
                int oldModel = triCurrentModel;
                if (agentAwaitingDeploy && parsed.Model == agentRequestedModel)
                {
                    triPreviousModel = agentModelBeforeCommand;
                    agentAwaitingDeploy = false;
                    agentCommandSentAt = DateTime.MinValue;
                }
                else if (oldModel >= 0 && oldModel != parsed.Model) triPreviousModel = oldModel;
                triCurrentModel = parsed.Model;
                triStatus = triStatus ?? new TriModelStatus();
                triStatus.Model = parsed.Model;
                triStatus.Epoch = parsed.Epoch;
                agentPlanExpectedEpoch = parsed.Epoch;
                triHasDeployBaseline = false;
                triAwaitingDisplayBaseline = true;
                agentStageLabel.Text = "执行：配置已生效，正在观察新帧发布；协议未提供独立上屏确认。";
                modelLabel.Text = string.Format("板端  {0}  /  epoch {1}", TriAgentInterpreter.ModelName(parsed.Model), parsed.Epoch);
                AppendLog("配置生效：" + TriAgentInterpreter.ModelName(parsed.Model) + "，epoch=" + parsed.Epoch + "。已区分于实际上屏。");
                SendTriByte('s');
                UpdateAgentAvailability();
                return;
            }
            if (parsed.Kind == TriModelLineKind.Help)
            {
                if (!line.Contains("telemetry=1")) ResetMetrics("固件未提供遥测");
                agentStageLabel.Text = protocol3
                    ? String.Format("执行：protocol=3；Ink={0}，马赛克风格={1}，漫画风格={2}。", inkToneCapable ? "支持" : "未声明", gridMapCapable ? "支持" : "未声明", a2Capable ? "支持" : "未声明")
                    : "执行：板端能力见 HELP 原始回报。";
                return;
            }
            if (parsed.Kind == TriModelLineKind.Busy)
            {
                agentStageLabel.Text = "执行：板端返回 busy，当前请求仍保留，未重复发送。";
                agentAwaitingDeploy = false;
                agentDisplayEvidencePending = false;
                agentCommandSentAt = DateTime.MinValue;
                UpdateAgentAvailability();
                return;
            }
            if (parsed.Kind == TriModelLineKind.Fault || parsed.Kind == TriModelLineKind.Error)
            {
                agentStageLabel.Text = "执行：板端拒绝或进入故障隔离，请查询 STATUS。";
                agentAwaitingDeploy = false;
                agentDisplayEvidencePending = false;
                agentCommandSentAt = DateTime.MinValue;
                UpdateAgentAvailability();
            }
        }

        private void UpdateTriAgentFromStatus(TriModelStatus status)
        {
            string state = status.State == 2 || status.Phase == 2 ? "切换中" : status.State == 3 || status.Phase == 255 ? "故障隔离" : "运行中";
            if (triAwaitingDisplayBaseline && agentDisplayEvidencePending && status.Model == agentPlanExpectedModel && status.Epoch >= agentPlanExpectedEpoch)
            {
                agentDisplayBaseline = status.Frames;
                triHasDeployBaseline = true;
                triAwaitingDisplayBaseline = false;
            }
            agentStageLabel.Text = "板端：" + state + " · 模型 " + TriAgentInterpreter.ModelName(status.Model) + " · epoch " + status.Epoch + " · frames " + status.Frames;
            if (status.State == 3 || status.Phase == 255)
            {
                agentDisplayEvidencePending = false;
                SetConnectionState("板端故障", Danger, Color.FromArgb(37, 28, 37));
            }
            else if (agentDisplayEvidencePending && agentPlanExpectedModel >= 0 && status.Model == agentPlanExpectedModel && status.Epoch >= agentPlanExpectedEpoch && triHasDeployBaseline && status.Frames != agentDisplayBaseline)
            {
                agentDisplayEvidencePending = false;
                agentStageLabel.Text = "执行：部署后 STATUS 帧计数已变化；这不代表 HDMI 已确认上屏。";
                SetConnectionState(protocol3 ? "protocol=3 运行" : "三模型运行", Accent, AccentSoft);
            }
            else SetConnectionState(protocol3 ? "protocol=3 运行" : "三模型运行", Accent, AccentSoft);
            if (lastMetricsAt == DateTime.MinValue)
            {
                healthLabel.Text = "运行状态  " + state;
                healthLabel.ForeColor = status.State == 3 || status.Phase == 255 || status.Error != 0 ? Danger : Accent;
                sourceLabel.Text = "任务源帧  " + status.Source;
            }
            UpdateAgentAvailability();
        }

        private void SendView(byte mode)
        {
            if(mode>1)return;
            if (serialUsesTriProtocol)
            {
                if(!CanSwitchPreview) { AppendLog("原画切换未发送：请确认连接、p/e/v能力及新鲜稳定状态。");return; }
                if(triPreview.Shown==mode) { AppendLog(mode==1?"当前已是原画720P。":"当前已是风格画面。");return; }
                InvalidateAgentPlanOnInputChange();WritePreviewRequest(mode);
                return;
            }
            if (serial == null || !serial.IsOpen)
            {
                AppendLog("尚未连接旧版 Mosaic 帧协议设备。");
                return;
            }
            try
            {
                SendCommand(HostProtocol.SetView, new byte[] { mode });
                AppendLog(mode == 0 ? "请求切换为风格画面。" : "请求切换为原始画面。");
            }
            catch (Exception error) { AppendLog("发送命令失败: " + error.Message); }
        }

        private void HandleFrame(ProtocolFrame frame)
        {
            lastFrameAt = DateTime.Now;
            noResponseLogged = false;
            if (frame.Type == HostProtocol.Info)
            {
                DeviceInfo info = DeviceInfo.Parse(frame.Payload);
                if (info == null || info.FirmwareMagic != 0x4C315D13)
                {
                    AppendLog("收到不匹配的固件信息。");
                    return;
                }
                modelLabel.Text = string.Format("固件  v{0}  模型 CRC {1:X8}", info.FirmwareVersion, info.WeightsCrc);
                AppendLog(string.Format("协议握手成功: protocol={0}, firmware={1}", info.ProtocolVersion, info.FirmwareVersion));
                SetConnectionState("已连接", Accent, AccentSoft);
                styleButton.Enabled = true;
                originalButton.Enabled = true;
                return;
            }
            if (frame.Type == HostProtocol.Status)
            {
                DeviceStatus status = DeviceStatus.Parse(frame.Payload);
                if (status != null) UpdateStatus(status);
                return;
            }
            if (frame.Type == HostProtocol.Ack && frame.Payload.Length >= 3)
            {
                if (frame.Payload[0] == HostProtocol.SetView)
                {
                    SetViewSelection(frame.Payload[2], true);
                    AppendLog(frame.Payload[2] == 0 ? "已切换为风格画面。" : "已切换为原始画面。");
                }
                return;
            }
            if (frame.Type == HostProtocol.Error)
                AppendLog("设备拒绝了命令。");
        }

        private DateTime lastMetricsAt = DateTime.MinValue;
        private readonly CameraSourceRate cameraSourceRate = new CameraSourceRate();
        private Func<double> cameraMetricClock = delegate { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; };

        private void ResetMetrics(string message)
        {
            lastMetricsAt = DateTime.MinValue;
            cameraSourceRate.Reset();
            publishedFpsView=null;
            captureValue.Text = processValue.Text = publishValue.Text = hdmiValue.Text = "--";
            captureSub.Text = processSub.Text = publishSub.Text = hdmiSub.Text = message;
            healthLabel.Text = "运行状态  --";
            sourceLabel.Text = "源帧  --";
            queueLabel.Text = "调度计数  --";
            runtimeLabel.Text = "运行时间  --";
            fpsChart.ClearValues();
        }

        private void UpdateStatus(DeviceStatus status, bool ascii = false, UInt32 seconds = 0)
        {
            double? cameraFps = cameraSourceRate.Observe(status.CameraSource, cameraMetricClock());
            captureValue.Text = cameraFps.HasValue ? cameraFps.Value.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) : "--";
            processValue.Text = status.ProcessFps.ToString();
            publishValue.Text = status.PublishFps.ToString();
            hdmiValue.Text = status.HdmiFps.ToString();
            captureSub.Text = "源帧 " + status.CameraSource.ToString("N0") + " · 入缓存 " + status.CaptureFps + " FPS";
            processSub.Text = status.Processed.ToString("N0") + " 帧";
            publishSub.Text = status.Published.ToString("N0") + " 帧";
            hdmiSub.Text = status.HdmiFrames.ToString("N0") + " 帧";
            publishValue.ForeColor = Accent;
            bool fault = (status.State & 0x800) != 0 || status.Invalid != 0 || (!ascii && status.NoSlot != 0)
                || (ascii && triStatus != null && (triStatus.State == 3 || triStatus.Phase == 255 || triStatus.Error != 0));
            healthLabel.Text = fault ? "运行状态  异常" : "运行状态  正常";
            healthLabel.ForeColor = fault ? Danger : Accent;
            sourceLabel.Text = string.Format("采集源帧  {0}\n显示源帧  {1}", status.CameraSource, status.DisplaySource);
            queueLabel.Text = string.Format("重选计数  {0}\n无空闲缓存  {1}", status.Selected, status.NoSlot);
            TimeSpan uptime = ascii ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMilliseconds(status.UptimeMs);
            runtimeLabel.Text = string.Format("运行时间  {0:00}:{1:00}:{2:00}\n任务周期  {3:N0}", (int)uptime.TotalHours, uptime.Minutes, uptime.Seconds, status.LastJobCycles);
            fpsChart.AddValue(status.PublishFps);
            publishedFpsView=status.ViewMode;
            if(ascii)UpdatePreviewControls();else SetViewSelection(status.ViewMode,true);
            if (!ascii || fault) SetConnectionState(fault ? "设备异常" : "实时运行", fault ? Danger : Accent, fault ? Color.FromArgb(250, 226, 223) : AccentSoft);
        }

        private void SetViewSelection(byte mode, bool enabled)
        {
            styleButton.Enabled = enabled;
            originalButton.Enabled = enabled;
            styleButton.BackColor = mode == 0 ? Accent : Surface;
            styleButton.ForeColor = mode == 0 ? Color.White : Ink;
            originalButton.BackColor = mode == 1 ? Accent : Surface;
            originalButton.ForeColor = mode == 1 ? Color.White : Ink;
        }

        private void CheckConnectionFreshness()
        {
            if (serial == null || !serial.IsOpen) return;
            if (serialUsesTriProtocol)
            {
                if (lastMetricsAt != DateTime.MinValue && (DateTime.Now - lastMetricsAt).TotalSeconds > 2.5)
                    ResetMetrics("遥测超时");
                if (lastTriStatusQueryAt == DateTime.MinValue || (DateTime.Now - lastTriStatusQueryAt).TotalSeconds >= 1.0)
                { SendTriByte('s');if(triPreviewCapable)SendTriByte('v'); }
                UpdateAgentAvailability();
                if (lastFrameAt == DateTime.MinValue)
                {
                    if (!noResponseLogged && serialOpenedAt != DateTime.MinValue && (DateTime.Now - serialOpenedAt).TotalSeconds > 2.5)
                    {
                        noResponseLogged = true;
                        AppendLog("串口已打开但没有收到三模型 STATUS；请核对端口和当前固件。");
                        SetConnectionState("无三模型响应", Danger, Color.FromArgb(250, 226, 223));
                    }
                }
                else if ((DateTime.Now - lastFrameAt).TotalSeconds > 2.5 && !noResponseLogged)
                {
                    noResponseLogged = true;
                    AppendLog("三模型状态超过 2.5 秒未更新。");
                    SetConnectionState("三模型超时", Warning, Color.FromArgb(251, 241, 220));
                }
                if (agentCommandSentAt != DateTime.MinValue && (DateTime.Now - agentCommandSentAt).TotalSeconds > 2.0 && agentPlanExpectedModel >= 0 && triStatus != null && triStatus.Model != agentPlanExpectedModel && !triStatus.IsSwitching)
                {
                    agentStageLabel.Text = "执行：尚未确认配置结果；结果未知，请检查 STATUS，未自动重发。";
                    agentCommandSentAt = DateTime.MinValue;
                }
                return;
            }
            if (lastFrameAt == DateTime.MinValue)
            {
                if (!noResponseLogged && serialOpenedAt != DateTime.MinValue && (DateTime.Now - serialOpenedAt).TotalSeconds > 2.5)
                {
                    noResponseLogged = true;
                    AppendLog("串口已打开但没有收到设备协议帧；当前选择的端口可能不是 UART 通道。");
                    SetConnectionState("无设备响应", Danger, Color.FromArgb(250, 226, 223));
                }
                return;
            }
            if ((DateTime.Now - lastFrameAt).TotalSeconds > 2.0 && !noResponseLogged)
            {
                noResponseLogged = true;
                AppendLog("遥测超过 2 秒未更新，请检查串口和设备运行状态。");
                SetConnectionState("遥测超时", Warning, Color.FromArgb(251, 241, 220));
            }
        }

        private void SetConnectionState(string text, Color foreground, Color background)
        {
            bool ok = text == "已连接" || text == "实时运行" || text == "启动成功" || text == "双模型运行" || text == "三模型运行" || text == "protocol=3 运行" || text == "三模型已连接" || text == "板端已连接";
            bool waiting = text == "识别 UART" || text == "等待遥测" || text == "等待三模型状态" || text == "等待板端状态" || text == "正在下载" || text == "三模型超时";
            lampActive = ok || waiting;
            connectionLabel.Text = text;
            connectionLabel.ForeColor = ok ? Color.FromArgb(85, 255, 153) : (waiting ? Warning : Danger);
            connectionLabel.BackColor = Surface;
            connectionLabel.Padding = new Padding(17, 0, 0, 0);
            connectionLabel.Paint -= PaintConnectionGlow;
            connectionLabel.Paint += PaintConnectionGlow;
            connectionLabel.Invalidate();
        }

        private void PaintConnectionGlow(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96f;
            float cx = 10 * scale, cy = connectionLabel.Height / 2f;
            for (int radius = 10; radius >= 4; radius -= 2)
                using (SolidBrush glow = new SolidBrush(Color.FromArgb((int)(34 * lampPulse), connectionLabel.ForeColor)))
                    e.Graphics.FillEllipse(glow, cx - radius * scale * lampPulse, cy - radius * scale * lampPulse, radius * 2 * scale * lampPulse, radius * 2 * scale * lampPulse);
            using (SolidBrush dot = new SolidBrush(connectionLabel.ForeColor))
                e.Graphics.FillEllipse(dot, cx - 3 * scale, cy - 3 * scale, 6 * scale, 6 * scale);
        }

        private void StartDownload()
        {
            if (downloading) return;
            string bitstream = bitstreamBox.Text.Trim();
            string firmware = firmwareBox.Text.Trim();
            string debugConfig = debugConfigBox.Text.Trim();
            bool onlyBitstream = onlyBitstreamCheck.Checked;
            if (!File.Exists(bitstream))
            {
                AppendLog("找不到 FPGA 位流文件: " + bitstream);
                return;
            }
            if (!onlyBitstream && (!File.Exists(firmware) || !File.Exists(debugConfig)))
            {
                AppendLog("完整启动需要配套的 tri640 ELF、BIT、模型 manifest 和调试配置 .cfg。");
                return;
            }
            DisconnectSerial();
            SaveSettings();
            string script = Path.Combine(hostRoot, "scripts", "Download-Host.ps1");
            if (!File.Exists(script))
            {
                AppendLog("未找到下载脚本: " + script);
                return;
            }
            downloading = true;
            downloadButton.Busy = true;
            downloadButton.Enabled = false;
            refreshButton.Enabled = false;
            connectButton.Enabled = false;
            SetConnectionState("正在下载", Warning, Color.FromArgb(251, 241, 220));
            AppendLog(onlyBitstream ? "开始下载所选 FPGA 位流（仅配置 SRAM）。" : "开始下载所选位流并启动对应主机固件。");
            Thread worker = new Thread(delegate()
            {
                int exitCode = -1;
                string failure = null;
                try
                {
                    ProcessStartInfo start = new ProcessStartInfo();
                    start.FileName = "powershell.exe";
                    start.Arguments = "-NoProfile -ExecutionPolicy Bypass -File " + QuoteArgument(script) +
                        " -BoardConnected -Bitstream " + QuoteArgument(bitstream) +
                        " -EfinityHome " + QuoteArgument(efinityHome) +
                        " -OpenOcd " + QuoteArgument(openOcdPath);
                    if (onlyBitstream) start.Arguments += " -OnlyBitstream";
                    else start.Arguments += " -Firmware " + QuoteArgument(firmware) + " -DebugConfig " + QuoteArgument(debugConfig);
                    start.WorkingDirectory = hostRoot;
                    start.UseShellExecute = false;
                    start.CreateNoWindow = true;
                    start.RedirectStandardOutput = true;
                    start.RedirectStandardError = true;
                    using (Process process = Process.Start(start))
                    {
                        process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs args) { if (args.Data != null) AppendLogSafe(args.Data); };
                        process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs args) { if (args.Data != null) AppendLogSafe(args.Data); };
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        process.WaitForExit();
                        exitCode = process.ExitCode;
                    }
                }
                catch (Exception error) { failure = error.Message; }
                BeginInvoke(new Action(delegate { FinishDownload(exitCode, failure); }));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private static string QuoteArgument(string value)
        {
            if (value == null) return "\"\"";
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private void FinishDownload(int exitCode, string failure)
        {
            downloading = false;
            downloadButton.Busy = false;
            downloadButton.Enabled = true;
            refreshButton.Enabled = true;
            autoDetectButton.Enabled = true;
            connectButton.Enabled = portBox.Items.Count > 0;
            if (failure != null)
            {
                AppendLog("下载进程失败: " + failure);
                SetConnectionState("下载失败", Danger, Color.FromArgb(250, 226, 223));
            }
            else if (exitCode != 0)
            {
                AppendLog("下载失败，退出码 " + exitCode + "。");
                SetConnectionState("下载失败", Danger, Color.FromArgb(250, 226, 223));
            }
            else
            {
                if (onlyBitstreamCheck.Checked)
                    AppendLog("FPGA 位流 SRAM 下载成功。通用位流模式不包含 UART 固件启动与帧率遥测。");
                else
                    AppendLog("下载和启动自检通过，正在自动识别 UART 并连接实时遥测。");
                SetConnectionState("启动成功", Accent, AccentSoft);
            }
            RefreshPorts();
            if (failure == null && exitCode == 0 && !onlyBitstreamCheck.Checked) StartAutoDetect();
        }

        internal void ShowVisualPreview()
        {
            // Explicit screenshot-only fixture, never used by the normal launch path.
            staleTimer.Stop();
            Text = "UI 效果预览 / 模拟数据 · 未连接设备";
            UpdateStatus(new DeviceStatus { CaptureFps = 30, ProcessFps = 17, PublishFps = 16, HdmiFps = 60, Captured = 9213, Processed = 5139, Published = 5139, HdmiFrames = 18798, UptimeMs = 307000 });
            for (int i = 0; i < 70; i++) fpsChart.AddValue(i % 15 < 4 ? 16 : 17);
            connectionLabel.Text = "效果预览";
            modelLabel.Text = "模拟数据 · 仅检查界面效果";
            AppendLog("UI 效果预览：数字与曲线为模拟数据，未连接设备。");
        }

        private void AppendLogSafe(string message)
        {
            if (IsDisposed) return;
            BeginInvoke(new Action<string>(AppendLog), message);
        }

        private void AppendLog(string message)
        {
            if (logBox.TextLength > 50000) logBox.Text = logBox.Text.Substring(logBox.TextLength - 30000);
            logBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }
    }
}
