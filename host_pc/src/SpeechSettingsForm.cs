using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class SpeechSettingsForm : Form
    {
        private readonly ComboBox devices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ProgressBar meter = new ProgressBar { Dock = DockStyle.Fill, Maximum = 100 };
        private readonly Label status = new Label { Dock = DockStyle.Fill };
        private readonly Button test = new Button { Text = "检测麦克风", AutoSize = true };
        private readonly Timer timer = new Timer { Interval = 100 };
        private MicrophoneInput capture;
        private DateTime started;
        internal static string SelectedDeviceName = LoadDevice();
        private static string SettingsPath { get { return Path.Combine(AppPaths.LocalData, "MosaicConsole", "microphone.txt"); } }
        private static string LoadDevice() { try { return File.ReadAllText(SettingsPath).Trim(); } catch { return String.Empty; } }
        internal static MicrophoneInput OpenSelected()
        {
            MicrophoneDevice device = MicrophoneInput.Devices().FirstOrDefault(d => d.Name == SelectedDeviceName);
            if (!String.IsNullOrEmpty(SelectedDeviceName) && device == null)
                throw new IOException("已选麦克风不在线：" + SelectedDeviceName + "。请重连耳机，或打开“麦克风设置”重新选择。");
            return new MicrophoneInput(device == null ? UInt32.MaxValue : device.Id);
        }
        internal static string DeviceDescription { get { return String.IsNullOrEmpty(SelectedDeviceName) ? "Windows 默认输入" : SelectedDeviceName; } }

        internal SpeechSettingsForm()
        {
            Text = "麦克风设置与检测"; Size = new Size(620, 340); MinimumSize = Size;
            StartPosition = FormStartPosition.CenterParent; Font = new Font("Microsoft YaHei UI", 9);
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 6 };
            foreach (int h in new[] { 34, 38, 34, 58, 60, 40 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            layout.Controls.Add(new Label { Text = "选择实际说话的麦克风；蓝牙耳机请先连接，再刷新。", Dock = DockStyle.Fill }, 0, 0);
            FlowLayoutPanel row = new FlowLayoutPanel { Dock = DockStyle.Fill };
            devices.Width = 435; devices.Dock = DockStyle.None;
            Button refresh = new Button { Text = "刷新", AutoSize = true };
            row.Controls.Add(devices); row.Controls.Add(refresh); refresh.Click += delegate { StopTest(); Reload(); };
            layout.Controls.Add(row, 0, 1); layout.Controls.Add(meter, 0, 2); layout.Controls.Add(status, 0, 3);
            layout.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "点“检测麦克风”后说话，观察音量。若耳机不在列表或没有音量，请检查 Windows“设置 → 系统 → 声音 → 输入”和麦克风权限。检测不保存录音，也不调用 DeepSeek。" }, 0, 4);
            FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
            Button save = new Button { Text = "保存选择", AutoSize = true };
            buttons.Controls.Add(test); buttons.Controls.Add(save); layout.Controls.Add(buttons, 0, 5);
            test.Click += delegate { if (capture != null) { StopTest(); return; } StartTest(); };
            save.Click += delegate {
                MicrophoneDevice chosen = devices.SelectedItem as MicrophoneDevice;
                if (chosen == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, chosen.Id == UInt32.MaxValue ? String.Empty : chosen.Name);
                SelectedDeviceName = chosen.Id == UInt32.MaxValue ? String.Empty : chosen.Name;
                DialogResult = DialogResult.OK; Close();
            };
            devices.SelectedIndexChanged += delegate { StopTest(); };
            timer.Tick += delegate {
                if (capture == null) return;
                meter.Value = capture.Level;
                status.Text = capture.Peak < 2 ? "暂未收到明显声音，请对所选麦克风说话。" : "已收到声音；峰值 " + capture.Peak + "/100。";
                if ((DateTime.Now - started).TotalSeconds >= 10) StopTest();
            };
            Controls.Add(layout); Reload();
        }
        private void Reload()
        {
            devices.Items.Clear(); devices.Items.Add(new MicrophoneDevice { Id = UInt32.MaxValue, Name = "跟随 Windows 默认输入" });
            foreach (MicrophoneDevice d in MicrophoneInput.Devices()) devices.Items.Add(d);
            devices.SelectedIndex = 0;
            for (int i = 1; i < devices.Items.Count; i++) if (((MicrophoneDevice)devices.Items[i]).Name == SelectedDeviceName) devices.SelectedIndex = i;
            status.Text = (devices.Items.Count - 1) + " 个可用输入设备。识别引擎：" + "阿里云百炼中文转写";
        }
        private void StartTest()
        {
            try {
                MicrophoneDevice selected = devices.SelectedItem as MicrophoneDevice;
                if (selected == null) return;
                capture = new MicrophoneInput(selected.Id, false); started = DateTime.Now;
                test.Text = "停止检测"; devices.Enabled = false; timer.Start();
            } catch (Exception e) { status.Text = e.Message; StopTest(); }
        }
        private void StopTest()
        {
            timer.Stop();
            if (capture != null) { int peak = capture.Peak; capture.Dispose(); capture = null; status.Text = peak < 2 ? "未检测到明显声音：请检查所选设备、静音键与权限。" : "检测完成，峰值 " + peak + "/100。"; }
            meter.Value = 0; test.Text = "检测麦克风"; devices.Enabled = true;
        }
        protected override void Dispose(bool disposing) { if (disposing) { StopTest(); timer.Dispose(); } base.Dispose(disposing); }
    }
}
