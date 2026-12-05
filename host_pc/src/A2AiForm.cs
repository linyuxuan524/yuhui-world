using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed partial class A2AiForm : Form
    {
        private readonly Func<GridBoardState> board;
        private readonly Action<byte[]> send;
        private readonly Action beforeListen;
        private readonly Func<DeepSeekSettings, string, A2ParameterPlan, string> request;
        private readonly TextBox input = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly TextBox detail = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly Label status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Button generate = new Button { Text = "DeepSeek 生成", AutoSize = true };
        private readonly Button confirm = new Button { Text = "确认部署", AutoSize = true };
        private readonly Button restore = new Button { Text = "恢复默认", AutoSize = true };
        private readonly Button export = new Button { Text = "导出参数包", AutoSize = true };
        private readonly Button cancel = new Button { Text = "取消本次请求", AutoSize = true };
        private readonly CheckBox autoApply = new CheckBox { Text = "生成后自动应用", Checked = true, AutoSize = true };
        private readonly Timer timer = new Timer { Interval = 500 };
        private readonly A2PalettePreview preview = new A2PalettePreview { Dock = DockStyle.Fill };
        private readonly Dictionary<string, A2ParameterPlan> known = new Dictionary<string, A2ParameterPlan>();
        internal static string TestHistoryDirectory;
        private DeepSeekSettings settings;
        private A2ParameterPlan current = A2ParameterPlan.Default();
        private A2ParameterPlan previous;
        private A2ParameterPlan proposed;
        private A2ParameterPlan sent;
        private A2ParameterPlan sentPrevious;
        private int revision;
        private int proposalEpoch = -1;
        private uint proposalConfig;
        private uint proposalCrc;
        private uint requestId;
        private uint expectedCrc;
        private bool requesting;
        private bool executing;
        private DateTime started;
        private string appliedRecord;
        private bool currentKnown;
        private uint currentConfig;

        public bool Executing { get { return executing; } }

        internal void SetInput(string text) { input.Text = text ?? String.Empty; }

        public A2AiForm(Func<GridBoardState> state, Action<byte[]> sender, Action stopOtherSpeech = null,
            Func<DeepSeekSettings, string, A2ParameterPlan, string> requester = null)
        {
            board = state;
            send = sender;
            beforeListen = stopOtherSpeech;
            request = requester ?? DeepSeekA2Client.Request;
            Text = "漫画风格 · DeepSeek";
            Size = new Size(840, 690);
            MinimumSize = new Size(760, 600);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.FromArgb(245, 247, 249);
            try { settings = DeepSeekSettings.Load(); } catch { settings = new DeepSeekSettings(); }

            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(14) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 138));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));

            FlowLayoutPanel top = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            Button config = new Button { Text = "API 设置", AutoSize = true };
            Button test = new Button { Text = "测试 API", AutoSize = true };
            Button mono = new Button { Text = "黑白版画", AutoSize = true };
            Button blueGold = new Button { Text = "蓝金版画", AutoSize = true };
            config.Click += delegate { ConfigureApi(); };
            test.Click += async delegate { await TestApi(); };
            restore.Click += delegate { OfferPreset(A2ParameterPlan.Default()); };
            mono.Click += delegate { OfferPreset(A2ParameterPlan.Preset("monochrome")); };
            blueGold.Click += delegate { OfferPreset(A2ParameterPlan.Preset("blue_gold")); };
            export.Click += delegate { Export(); };
            top.Controls.AddRange(new Control[] { config, test, restore, mono, blueGold, export });
            layout.Controls.Add(top, 0, 0);
            layout.Controls.Add(input, 0, 1);

            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            generate.Click += async delegate { await Generate(); };
            confirm.Click += delegate { Deploy(); };
            cancel.Click += delegate { CancelPending(); };
            autoApply.CheckedChanged += delegate { revision++; proposed = null; RefreshState(); };
            actions.Controls.AddRange(new Control[] { generate, confirm, cancel, autoApply });
            layout.Controls.Add(actions, 0, 2);
            layout.Controls.Add(BuildSpeechBar(), 0, 3);
            layout.Controls.Add(BuildPreview(), 0, 4);
            layout.Controls.Add(detail, 0, 5);
            layout.Controls.Add(status, 0, 6);
            Label note = new Label {
                Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Color.DimGray,
                Text = "可说：漫画改成蓝金版画，暗部再浓一点。可调整配色、亮度、对比度和轮廓。"
            };
            layout.Controls.Add(note, 0, 7);
            Controls.Add(layout);

            input.TextChanged += delegate { revision++; proposed = null; RefreshState(); };
            detail.Text = "默认 漫画风格 参数：brightness=0，tint=[0,0,0]，contrast_q8=256，outline_strength=2。";
            status.Text = "等待生成 漫画风格 参数方案。";
            timer.Tick += delegate { RefreshState(); };
            timer.Start();
            RefreshState();
            FormClosing += delegate(object senderObject, FormClosingEventArgs args) {
                if (args.CloseReason == CloseReason.UserClosing) { args.Cancel = true; Hide(); }
            };
            VisibleChanged += delegate { if (!Visible) { revision++; proposed = null; StopVoiceInput(); } };
        }

        private Control BuildPreview()
        {
            Panel panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(16) };
            Label title = new Label { Dock = DockStyle.Top, Height = 28, Text = "调色板预览（非摄像头实拍） · 原版 / 当前 / 待部署", Font = new Font(Font, FontStyle.Bold) };
            panel.Controls.Add(preview);
            panel.Controls.Add(title);
            return panel;
        }

        private void ConfigureApi()
        {
            using (Form dialog = new Form { Text = "DeepSeek API 设置", Size = new Size(620, 300), StartPosition = FormStartPosition.CenterParent, Font = Font })
            {
                TableLayoutPanel panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 4 };
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                TextBox endpoint = new TextBox { Text = settings.Endpoint, Dock = DockStyle.Fill };
                TextBox model = new TextBox { Text = settings.Model, Dock = DockStyle.Fill };
                TextBox key = new TextBox { Text = settings.Key, Dock = DockStyle.Fill, UseSystemPasswordChar = true };
                string[] labels = { "API 地址", "模型名称", "API Key" };
                TextBox[] boxes = { endpoint, model, key };
                for (int i = 0; i < 3; i++) { panel.Controls.Add(new Label { Text = labels[i], AutoSize = true }, 0, i); panel.Controls.Add(boxes[i], 1, i); }
                Button save = new Button { Text = "保存", AutoSize = true };
                save.Click += delegate {
                    try {
                        DeepSeekSettings next = new DeepSeekSettings { Endpoint = endpoint.Text.Trim(), Model = model.Text.Trim(), Key = key.Text.Trim() };
                        next.Save(); settings = next; dialog.DialogResult = DialogResult.OK;
                    } catch (Exception error) { MessageBox.Show(dialog, error.Message); }
                };
                panel.Controls.Add(save, 1, 3); dialog.Controls.Add(panel); dialog.ShowDialog(this);
            }
        }

        private async Task TestApi()
        {
            if (requesting || executing || voiceEngine != null || voiceDecoding) return;
            int ticket = ++revision; requesting = true; status.Text = "正在测试 DeepSeek 漫画风格 API…"; RefreshState();
            try {
                string json = await Task.Run(() => request(settings, "保持当前参数，返回符合约定的 漫画风格 JSON。", current));
                A2ParameterPlan.Parse(json);
                if (!IsDisposed && ticket == revision) status.Text = "API 连接成功，漫画风格 格式和范围校验通过。";
            } catch (Exception error) { if (!IsDisposed && ticket == revision) status.Text = error.Message; }
            finally { requesting = false; if (!IsDisposed) RefreshState(); }
        }

        private async Task Generate()
        {
            if (requesting || executing || voiceEngine != null || voiceDecoding || IsDisposed || !Visible) return;
            GridBoardState snapshot = board().Snapshot();
            if (String.IsNullOrWhiteSpace(input.Text)) { status.Text = "请先输入 漫画风格 调整需求。"; return; }
            if (snapshot.Connected && snapshot.Busy) { status.Text = "板端正忙或有故障，请等待状态恢复后再生成。"; return; }
            if (snapshot.Connected && (!snapshot.Capable || !snapshot.Fresh)) { status.Text = "请先取得新鲜状态和 漫画风格 能力；当前不会发送。"; return; }
            RecoverContext(snapshot);
            string command = input.Text.Trim().TrimEnd('。', '！', '!');
            if (command == "恢复默认" || command == "恢复 漫画风格 默认参数") { OfferPreset(A2ParameterPlan.Default()); return; }
            if (command == "撤销" || command == "恢复上一配置") {
                if (!currentKnown || previous == null) { status.Text = "没有可核对的上一份 漫画风格 配置；未发送。"; return; }
                OfferPreset(previous); return;
            }
            if (snapshot.Connected && (!currentKnown || currentConfig != snapshot.ConfigId || current.Crc != snapshot.MapCrc)) {
                status.Text = "板端 漫画风格 当前参数未知，不能按默认值做相对调整。请明确恢复默认或选择一个完整版画预设后再调节。";
                return;
            }
            A2ParameterPlan context = current;
            int ticket = ++revision; bool apply = autoApply.Checked; bool ready = false; requesting = true; proposed = null; status.Text = "DeepSeek 正在生成 漫画风格 参数…"; RefreshState();
            try {
                string commandText = input.Text.Trim();
                string json = await Task.Run(() => request(settings, commandText, context));
                if (IsDisposed || !Visible || ticket != revision) return;
                GridBoardState after = board();
                if (after.Connected != snapshot.Connected || (snapshot.Connected && (after.Epoch != snapshot.Epoch || after.ConfigId != snapshot.ConfigId || after.MapCrc != snapshot.MapCrc)))
                    throw new InvalidOperationException("生成期间板端配置或连接变化，请重新生成。");
                A2ParameterPlan plan = A2ParameterPlan.ParseGenerated(json, context); SetProposal(plan); ready = true;
            } catch (Exception error) { if (!IsDisposed && ticket == revision) status.Text = error.Message; }
            finally { requesting = false; if (!IsDisposed) RefreshState(); }
            if (ready && snapshot.Connected && proposed.Crc == snapshot.MapCrc) { status.Text = "方案与板端当前参数相同，无需重复发送。"; return; }
            if (ready && apply && autoApply.Checked && ticket == revision && !IsDisposed && Visible) Deploy();
        }

        private void OfferPreset(A2ParameterPlan plan)
        {
            if (requesting || executing || voiceEngine != null || voiceDecoding) return;
            SetProposal(plan); if (autoApply.Checked) Deploy();
        }

        private void SetProposal(A2ParameterPlan plan)
        {
            GridBoardState state = board(); proposed = plan; proposalEpoch = state.Epoch; proposalConfig = state.ConfigId; proposalCrc = state.MapCrc;
            detail.Text = String.Format(CultureInfo.InvariantCulture,
                "196 字节 漫画风格 参数表（palette192 + near/strong），参数 CRC32 {0:x8}\r\nbrightness={1}, tint=[{2},{3},{4}], contrast_q8={5}, outline_strength={6}, near={7}, strong={8}\r\n{9}；配色={11}\r\n\r\n{10}",
                plan.Crc, plan.Brightness, plan.TintR, plan.TintG, plan.TintB, plan.ContrastQ8, plan.OutlineStrength, plan.Near, plan.Strong, plan.Reason, plan.Json, plan.PalettePreset);
            status.Text = state.Connected && state.Capable ? "方案已校验，等待部署。" : "方案可预览和导出；板端尚未连接或未声明 漫画风格 能力。";
            RefreshState();
        }

        private void Deploy()
        {
            if (IsDisposed || requesting || executing || voiceEngine != null || voiceDecoding || proposed == null) return;
            GridBoardState state = board();
            if (!state.Connected || !state.Capable || !state.Fresh || state.Busy) { status.Text = "方案已生成但未发送：请确认串口、漫画风格 能力、状态新鲜且板端空闲。"; RefreshState(); return; }
            if (state.Epoch != proposalEpoch || state.ConfigId != proposalConfig || state.MapCrc != proposalCrc) { proposed = null; status.Text = "板端 漫画风格 状态已变化，请重新生成方案。"; RefreshState(); return; }
            byte[] random = new byte[4]; using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
            requestId = BitConverter.ToUInt32(random, 0); if (requestId == 0) requestId = 1;
            RecoverContext(state);
            sent = proposed; sentPrevious = currentKnown && state.MapCrc == current.Crc ? current : null; expectedCrc = proposed.Crc; appliedRecord = null; started = DateTime.UtcNow; executing = true;
            try { send(proposed.Packet(requestId, unchecked((uint)state.Epoch))); proposed = null; status.Text = "漫画风格 参数包已发送，等待 A2_ACK。"; }
            catch (Exception error) { executing = false; sent = null; status.Text = "发送失败：" + error.Message; }
            RefreshState();
        }

        internal void Receive(string line)
        {
            if (!executing) return;
            if (line.StartsWith("CONFIG_ERR ", StringComparison.OrdinalIgnoreCase)) { HandleConfigError(line); return; }
            if (String.Equals(line, "ERR busy", StringComparison.OrdinalIgnoreCase) || String.Equals(line, "A2_BUSY", StringComparison.OrdinalIgnoreCase))
            {
                executing = false; sent = null; status.Text = "板端正忙，漫画风格 参数未重发；请等待 STATUS 空闲后重新生成。"; RefreshState(); return;
            }
            if (line.StartsWith("A2_ERR ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("FAULT ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("ERR fault", StringComparison.OrdinalIgnoreCase)) {
                executing = false; sent = null; status.Text = "板端拒绝或故障：" + line; RefreshState(); return;
            }
            bool ack = line.StartsWith("A2_ACK ", StringComparison.OrdinalIgnoreCase);
            bool applied = line.StartsWith("A2_APPLIED ", StringComparison.OrdinalIgnoreCase);
            bool published = line.StartsWith("A2_FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase);
            if (!ack && !applied && !published) return;
            Dictionary<string, string> values = GridAiForm.ParseFields(line);
            uint id, crc, epoch;
            if (!values.ContainsKey("id") || !UInt32.TryParse(values["id"], out id) || id != requestId ||
                !values.ContainsKey("crc") || !TryParseHex32(values["crc"], out crc) || crc != expectedCrc ||
                !values.ContainsKey("epoch") || !UInt32.TryParse(values["epoch"], out epoch)) return;
            uint requiredEpoch = unchecked((uint)proposalEpoch + (ack ? 0u : 1u));
            if (epoch != requiredEpoch) return;
            uint source;
            if (!values.ContainsKey("source") || !UInt32.TryParse(values["source"], out source)) return;
            if (ack) status.Text = "板端已接收并校验 漫画风格 参数，等待帧边界应用。";
            else if (applied) { ApplySent(); appliedRecord = line; status.Text = "漫画风格 参数已应用，等待新配置帧发布。"; }
            else { ApplySent(); executing = false; status.Text = "漫画风格 新配置帧已发布，耗时 " + (DateTime.UtcNow - started).TotalMilliseconds.ToString("F0") + " ms；尚无独立 HDMI 上屏确认。"; }
            RefreshState();
        }

        private void ApplySent()
        {
            if (sent == null) return;
            previous = sentPrevious; current = sent; currentKnown = true; currentConfig = requestId;
            Remember(requestId, current);
            sent = sentPrevious = null;
        }

        private string HistoryDirectory {
            get { return TestHistoryDirectory ?? Path.Combine(AppPaths.LocalData, "MosaicConsole", "a2-history-v1"); }
        }

        private static string ContextKey(uint id, uint crc) { return id.ToString(CultureInfo.InvariantCulture) + "_" + crc.ToString("x8"); }

        private void Remember(uint id, A2ParameterPlan plan)
        {
            string key = ContextKey(id, plan.Crc); known[key] = plan;
            try {
                Directory.CreateDirectory(HistoryDirectory);
                File.WriteAllText(Path.Combine(HistoryDirectory, key + ".json"), plan.Json, Encoding.UTF8);
            } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private void RecoverContext(GridBoardState state)
        {
            if (executing || !state.Connected || !state.Capable || !state.Fresh) return;
            if (currentKnown && currentConfig == state.ConfigId && current.Crc == state.MapCrc) return;
            if (appliedRecord != null && state.Epoch == proposalEpoch && state.ConfigId == proposalConfig && state.MapCrc == proposalCrc) return;
            A2ParameterPlan match = A2ParameterPlan.Default();
            if (match.Crc != state.MapCrc) {
                string key = ContextKey(state.ConfigId, state.MapCrc);
                if (!known.TryGetValue(key, out match)) {
                    try {
                        string path = Path.Combine(HistoryDirectory, key + ".json");
                        if (File.Exists(path) && new FileInfo(path).Length <= 16000) {
                            A2ParameterPlan saved = A2ParameterPlan.Parse(File.ReadAllText(path, Encoding.UTF8));
                            if (saved.Crc == state.MapCrc) match = saved;
                        }
                    } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { } catch (ArgumentException) { }
                }
            }
            previous = null;
            currentKnown = match != null;
            if (match != null) { current = match; currentConfig = state.ConfigId; }
        }

        private void HandleConfigError(string line)
        {
            Dictionary<string, string> values = GridAiForm.ParseFields(line);
            int code;
            if (!values.ContainsKey("code") || !Int32.TryParse(values["code"], NumberStyles.Integer, CultureInfo.InvariantCulture, out code))
            {
                executing = false; sent = null; status.Text = "板端返回未知 CONFIG_ERR，当前请求已结束；请查询 STATUS。"; RefreshState(); return;
            }
            bool alreadyApplied = appliedRecord != null;
            executing = false; sent = null;
            string detail = code == -1 ? "长度或格式错误" : code == -2 ? "包 CRC 错误" : code == -3 ? "request_id 或参数非法" : code == -4 ? "epoch 已过期" : code == -5 ? "忙或取消" : "未知错误";
            status.Text = alreadyApplied
                ? "漫画风格 参数已收到 APPLIED；随后 CONFIG_ERR code=" + code + "（" + detail + "），当前配置保留，状态待查询。"
                : "漫画风格 参数被拒绝：CONFIG_ERR code=" + code + "（" + detail + "），未自动重发。";
            RefreshState();
        }

        private static bool TryParseHex32(string value, out uint result)
        {
            string text = value == null ? "" : value.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);
            return UInt32.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result);
        }

        internal void Disconnected()
        {
            if (IsDisposed) return;
            revision++; StopVoiceInput(); executing = false; proposed = sent = sentPrevious = previous = null; currentKnown = false;
            status.Text = "连接已断开，未复位板端；重连后按 cfg/CRC 核对本机参数记录。"; RefreshState();
        }

        private void CancelPending()
        {
            revision++; proposed = null; StopVoiceInput(); status.Text = executing ? "漫画风格 参数已发出，不能撤回；请等待反馈。" : "本次 漫画风格 请求已取消。"; RefreshState();
        }

        private void RefreshState()
        {
            if (IsDisposed || Disposing) return;
            GridBoardState state = board();
            if (executing && (DateTime.UtcNow - started).TotalSeconds > 30) { executing = false; sent = null; status.Text = "等待 漫画风格 回执超时，实际状态未知；请查询 STATUS。"; }
            RecoverContext(state);
            preview.Current = currentKnown ? current : null; preview.Proposed = proposed ?? sent; preview.Invalidate();
            generate.Enabled = !requesting && !executing && voiceEngine == null && !voiceDecoding;
            confirm.Enabled = proposed != null && !requesting && !executing && voiceEngine == null && !voiceDecoding && state.Connected && state.Capable && state.Fresh && !state.Busy && state.Epoch == proposalEpoch && state.ConfigId == proposalConfig && state.MapCrc == proposalCrc;
            cancel.Enabled = requesting || executing || voiceEngine != null || voiceDecoding;
            autoApply.Enabled = !executing && voiceEngine == null && !voiceDecoding;
            voice.Enabled = !requesting && !executing;
            UpdateVoiceMeter();
        }

        private void Export()
        {
            using (SaveFileDialog dialog = new SaveFileDialog { Filter = "漫画风格 参数 JSON|*.json", FileName = "a2-parameters.json" }) {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                A2ParameterPlan plan = proposed ?? (currentKnown ? current : null);
                if (plan == null) { status.Text = "当前板端参数未知，请先生成方案或选择预设再导出。"; return; }
                try { File.WriteAllText(dialog.FileName, plan.Json, Encoding.UTF8); File.WriteAllBytes(Path.ChangeExtension(dialog.FileName, ".a2.bin"), plan.Parameters); status.Text = "已导出 JSON 和 196 字节 漫画风格 参数表。"; }
                catch (Exception error) { status.Text = error.Message; }
            }
        }

        internal Task SubmitVoice(string text, float confidence) { return SubmitVoiceCore(text, confidence, false); }
        internal async Task SubmitDecodedVoice(DecodedSpeech decoded) {
            await SubmitVoiceCore(decoded.Text, decoded.Confidence ?? Single.NaN, decoded.Usable && decoded.Engine == "SenseVoice");
            if (!IsDisposed && decoded.RawText != null && decoded.RawText != decoded.Text) voiceStatus.Text = "已按画风术语校正；原转写：" + decoded.RawText;
        }
        private async Task SubmitVoiceCore(string text, float confidence, bool neural)
        {
            if (IsDisposed || Disposing || requesting || executing) return;
            StopVoiceInput();
            input.Text = text ?? String.Empty;
            voiceStatus.Text = neural ? "SenseVoice 已识别，文字已填入。" : String.Format("识别置信度 {0:P0}；文字已填入。", confidence);
            if (String.IsNullOrWhiteSpace(text) || (!neural && (Single.IsNaN(confidence) || Single.IsInfinity(confidence) || confidence < AutomaticSpeechConfidence))) {
                voiceStatus.Text = Single.IsNaN(confidence) || Single.IsInfinity(confidence) ? "未识别到有效文字；未调用 DeepSeek，请重新说话。" : String.Format("语音识别把握不足（{0:P0}）：核对文字后点 DeepSeek 生成；未自动发送。", confidence);
                status.Text = "已保留识别文字，请核对后生成 漫画风格 参数。";
                RefreshState();
                return;
            }
            await Generate();
        }
    }

    internal sealed class A2PalettePreview : Control
    {
        internal A2ParameterPlan Current, Proposed;
        private readonly A2ParameterPlan original = A2ParameterPlan.Default();
        internal A2PalettePreview() { DoubleBuffered = true; BackColor = Color.White; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            A2ParameterPlan[] plans = { original, Current, Proposed };
            string[] labels = { "原版", "当前（按板端CRC核对）", "待部署" };
            int w = Math.Max(1, (Width - 32) / 3), h = Math.Max(4, Math.Min(20, (Height - 36) / 8));
            for (int p = 0; p < 3; p++) {
                int x0 = 8 + p * (w + 8);
                e.Graphics.DrawString(labels[p], Font, Brushes.DimGray, x0, 5);
                if (plans[p] == null) { e.Graphics.DrawString("未知 / 尚无方案", Font, Brushes.Gray, x0, 36); continue; }
                for (int i = 0; i < 64; i++) {
                    byte[] colors = plans[p].Parameters;
                    using (Brush brush = new SolidBrush(Color.FromArgb(colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2])))
                        e.Graphics.FillRectangle(brush, x0 + i % 8 * w / 8, 30 + i / 8 * h, Math.Max(1, w / 8), h);
                }
            }
        }
    }
}
