using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed class SpeechServiceSettings
    {
        public string Endpoint = "https://dashscope.aliyuncs.com/compatible-mode/v1";
        public string Model = "qwen3.8-omni-flash";
        public string Key = "";

        private static string FileName
        {
            get { return Path.Combine(AppPaths.LocalData, "MosaicConsole", "speech-service.json"); }
        }

        public static SpeechServiceSettings Load()
        {
            SpeechServiceSettings value = new SpeechServiceSettings();
            if (!File.Exists(FileName)) return value;
            Dictionary<string, string> data = GridPlan.Serializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FileName));
            if (data.ContainsKey("endpoint")) value.Endpoint = data["endpoint"];
            if (data.ContainsKey("model") && !String.IsNullOrWhiteSpace(data["model"])) value.Model = data["model"].Trim();
            Uri stored;
            if (Uri.TryCreate(value.Endpoint, UriKind.Absolute, out stored) &&
                (stored.Host.EndsWith(".cognitiveservices.azure.com", StringComparison.OrdinalIgnoreCase) || stored.Host.EndsWith(".api.cognitive.microsoft.com", StringComparison.OrdinalIgnoreCase)))
            {
                value.Endpoint = "https://dashscope.aliyuncs.com/compatible-mode/v1";
                value.Key = "";
                File.WriteAllText(FileName, GridPlan.Serializer.Serialize(new { endpoint = value.Endpoint, model = value.Model, key = "" }), Encoding.UTF8);
                return value;
            }
            if (data.ContainsKey("key") && !String.IsNullOrEmpty(data["key"]))
                value.Key = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(data["key"]), null, DataProtectionScope.CurrentUser));
            return value;
        }

        public void Save()
        {
            Uri ignored = GetUri();
            if (String.IsNullOrWhiteSpace(Model) || Model.Length > 128 || Model.IndexOfAny(new[] { '\r', '\n', '\0', ' ' }) >= 0)
                throw new InvalidDataException("请填写百炼控制台中可用的语音/多模态模型名称，例如 qwen3.8-omni-flash。");
            if (String.IsNullOrWhiteSpace(Key) || Key.Length > 512 || Key.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new InvalidDataException("请填写有效的阿里云百炼 API Key。");
            Directory.CreateDirectory(Path.GetDirectoryName(FileName));
            string encrypted = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(Key), null, DataProtectionScope.CurrentUser));
            File.WriteAllText(FileName, GridPlan.Serializer.Serialize(new { endpoint = Endpoint.Trim().TrimEnd('/'), model = Model.Trim(), key = encrypted }), Encoding.UTF8);
        }

        public Uri GetUri()
        {
            Uri uri;
            string value = (Endpoint ?? "").Trim().TrimEnd('/');
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || !String.IsNullOrEmpty(uri.UserInfo) ||
                !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment) ||
                !(uri.AbsolutePath == "/compatible-mode/v1" || uri.AbsolutePath == "/") ||
                !(String.Equals(uri.Host, "dashscope.aliyuncs.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".maas.aliyuncs.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("请填写阿里云百炼 HTTPS API 地址，例如 https://dashscope.aliyuncs.com/compatible-mode/v1。");
            string baseAddress = uri.AbsolutePath == "/" ? value.TrimEnd('/') + "/compatible-mode/v1" : value.TrimEnd('/');
            return new Uri(baseAddress + "/chat/completions");
        }

        public bool IsConfigured
        {
            get { try { GetUri(); return !String.IsNullOrWhiteSpace(Key); } catch { return false; } }
        }

        public static bool ShowDialog(IWin32Window owner)
        {
            SpeechServiceSettings current;
            try { current = Load(); } catch { current = new SpeechServiceSettings(); }
            using (Form form = new Form { Text = "中文语音识别服务", Width = 680, Height = 340, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            using (TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 5 })
            using (TextBox endpoint = new TextBox { Dock = DockStyle.Fill, Text = current.Endpoint })
            using (TextBox model = new TextBox { Dock = DockStyle.Fill, Text = current.Model })
            using (TextBox key = new TextBox { Dock = DockStyle.Fill, Text = current.Key, UseSystemPasswordChar = true })
            using (Label note = new Label { Dock = DockStyle.Fill, AutoSize = true, Text = "短录音会发送到阿里云百炼模型做中文转写；不会写入磁盘。截图所示账号可先填 qwen3.8-omni-flash；不要填 realtime 模型。密钥由当前 Windows 用户加密保存。", MaximumSize = new System.Drawing.Size(620, 75) })
            using (FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft })
            {
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
                layout.Controls.Add(new Label { Text = "Endpoint", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0); layout.Controls.Add(endpoint, 1, 0);
                layout.Controls.Add(new Label { Text = "模型", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1); layout.Controls.Add(model, 1, 1);
                layout.Controls.Add(new Label { Text = "百炼 API Key", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2); layout.Controls.Add(key, 1, 2);
                layout.Controls.Add(note, 0, 3); layout.SetColumnSpan(note, 2);
                if (String.IsNullOrWhiteSpace(endpoint.Text)) endpoint.Text = "https://dashscope.aliyuncs.com/compatible-mode/v1";
                Button save = new Button { Text = "保存", AutoSize = true };
                Button cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
                save.Click += delegate
                {
                    try { new SpeechServiceSettings { Endpoint = endpoint.Text.Trim(), Model = model.Text.Trim(), Key = key.Text }.Save(); form.DialogResult = DialogResult.OK; form.Close(); }
                    catch (Exception error) { MessageBox.Show(form, error.Message, "语音服务设置", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                buttons.Controls.Add(save); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 4); layout.SetColumnSpan(buttons, 2);
                form.Controls.Add(layout); form.AcceptButton = save; form.CancelButton = cancel;
                return form.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }

    internal static class QwenAsrClient
    {
        private const int MaxRequestJsonLength = 800000;

        public static Task<string> TranscribeAsync(SpeechServiceSettings settings, byte[] wav)
        {
            return Task.Run(delegate
            {
                try { return Transcribe(settings, wav); }
                finally { if (wav != null) Array.Clear(wav, 0, wav.Length); }
            });
        }

        private static string Transcribe(SpeechServiceSettings settings, byte[] wav)
        {
            if (settings == null || !settings.IsConfigured) throw new InvalidOperationException("请先在“识别设置”中填写阿里云百炼 API Key 和 Endpoint。");
            if (wav == null || wav.Length < 2048 || wav.Length > 400000) throw new InvalidDataException("录音为空或超过 12 秒，请重新录制。");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string json = BuildAudioRequestJson(settings, wav);
            byte[] body = Encoding.UTF8.GetBytes(json);
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(settings.GetUri());
            request.Method = "POST"; request.ContentType = "application/json; charset=utf-8";
            request.Headers["Authorization"] = "Bearer " + settings.Key;
            request.Timeout = 35000; request.ReadWriteTimeout = 35000; request.ContentLength = body.Length;
            try
            {
                using (Stream output = request.GetRequestStream()) output.Write(body, 0, body.Length);
            }
            catch (WebException error) { throw FormatRequestError(error); }
            finally { Array.Clear(body, 0, body.Length); }
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    return ParseTranscript(reader.ReadToEnd());
            }
            catch (WebException error) { throw FormatRequestError(error); }
        }

        private static InvalidOperationException FormatRequestError(WebException error)
        {
            HttpWebResponse response = error.Response as HttpWebResponse;
            string detail = "网络连接失败";
            if (response != null)
            {
                using (response)
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    string bodyText = reader.ReadToEnd();
                    Dictionary<string, object> payload = null;
                    try { payload = SpeechJsonSerializer().Deserialize<Dictionary<string, object>>(bodyText); } catch { }
                    object message;
                    if (payload != null && payload.TryGetValue("error", out message))
                    {
                        Dictionary<string, object> fields = message as Dictionary<string, object>; object text;
                        detail = fields != null && fields.TryGetValue("message", out text) ? Convert.ToString(text, CultureInfo.InvariantCulture) : Convert.ToString(message, CultureInfo.InvariantCulture);
                    }
                    else detail = "HTTP " + (int)response.StatusCode;
                    if (detail.Length > 300) detail = detail.Substring(0, 300);
                }
            }
            return new InvalidOperationException("阿里云百炼语音识别请求失败（模型权限或模型名请检查“识别设置”）：" + detail, error);
        }

        internal static string ParseTranscript(string json)
        {
            Dictionary<string, object> data = SpeechJsonSerializer().Deserialize<Dictionary<string, object>>(json);
            object raw;
            if (data == null || !data.TryGetValue("choices", out raw)) throw new InvalidDataException("百炼语音接口未返回识别结果。");
            System.Collections.ArrayList choices = raw as System.Collections.ArrayList;
            Dictionary<string, object> first = choices != null && choices.Count > 0 ? choices[0] as Dictionary<string, object> : null;
            object messageValue; Dictionary<string, object> message = first != null && first.TryGetValue("message", out messageValue) ? messageValue as Dictionary<string, object> : null;
            object content;
            if (message == null || !message.TryGetValue("content", out content)) throw new InvalidDataException("百炼语音接口没有返回转写文本。");
            string transcript = content as string;
            if (transcript == null)
            {
                StringBuilder joined = new StringBuilder();
                System.Collections.ArrayList parts = content as System.Collections.ArrayList;
                if (parts != null) foreach (object part in parts)
                {
                    Dictionary<string, object> item = part as Dictionary<string, object>; object value;
                    if (item != null && item.TryGetValue("text", out value) && value is string) joined.Append((string)value);
                }
                transcript = joined.ToString();
            }
            if (String.IsNullOrWhiteSpace(transcript)) throw new InvalidDataException("没有识别到中文语音，请靠近麦克风再试。");
            return transcript.Trim();
        }

        private static JavaScriptSerializer SpeechJsonSerializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxRequestJsonLength, RecursionLimit = 20 };
        }

        internal static string BuildAudioRequestJson(byte[] wav)
        {
            return BuildAudioRequestJson(new SpeechServiceSettings(), wav);
        }

        internal static string BuildAudioRequestJson(SpeechServiceSettings settings, byte[] wav)
        {
            string audio = "data:audio/wav;base64," + Convert.ToBase64String(wav);
            Dictionary<string, object> instruction = new Dictionary<string, object> { { "type", "text" }, { "text", "请将这段音频准确转写为简体中文，只返回转写文本，不要回答或翻译。" } };
            Dictionary<string, object> audioPart = new Dictionary<string, object> { { "type", "input_audio" }, { "input_audio", new Dictionary<string, object> { { "data", audio } } } };
            Dictionary<string, object> message = new Dictionary<string, object> { { "role", "user" }, { "content", new object[] { instruction, audioPart } } };
            Dictionary<string, object> payload = new Dictionary<string, object>
            {
                { "model", settings.Model }, { "messages", new object[] { message } }, { "stream", false }
            };
            return SpeechJsonSerializer().Serialize(payload);
        }
    }

    internal sealed class MicrophoneCapture : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)] private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)] private struct Header { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }
        [StructLayout(LayoutKind.Sequential)] private struct Position { public uint Type, Size; public uint Bytes; }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Callback(IntPtr input, uint message, IntPtr instance, IntPtr parameter1, IntPtr parameter2);
        [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr input, uint device, ref Format format, Callback callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr input, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr input, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr input, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInGetPosition(IntPtr input, ref Position position, uint size);
        private const uint CallbackFunction = 0x00030000, DataMessage = 0x3c0, PositionBytes = 1;
        private const int MaxSeconds = 12;
        private readonly Callback callback;
        private readonly object gate = new object();
        private readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        private IntPtr input, headerMemory, sampleMemory;
        private readonly int headerSize = Marshal.SizeOf(typeof(Header));
        private bool prepared, disposed;
        private int level;

        public MicrophoneCapture() { callback = OnCallback; }
        public int Level
        {
            get
            {
                if (input == IntPtr.Zero) return 0;
                Position position = new Position { Type = PositionBytes, Size = (uint)Marshal.SizeOf(typeof(Position)) };
                if (waveInGetPosition(input, ref position, position.Size) != 0) return 0;
                return (int)Math.Min(100u, position.Bytes * 100u / (MaxSeconds * 32000u));
            }
        }
        public int Seconds { get { return (int)Math.Min(MaxSeconds, clock.Elapsed.TotalSeconds); } }

        public void Start()
        {
            Format format = new Format { Tag = 1, Channels = 1, Rate = 16000, BytesPerSecond = 32000, Align = 2, Bits = 16, Extra = 0 };
            uint result = waveInOpen(out input, 0xffffffff, ref format, callback, IntPtr.Zero, CallbackFunction);
            Check(result, "打开默认麦克风");
            sampleMemory = Marshal.AllocHGlobal(MaxSeconds * 32000);
            headerMemory = Marshal.AllocHGlobal(headerSize);
            Header header = new Header { Data = sampleMemory, Length = MaxSeconds * 32000 };
            Marshal.StructureToPtr(header, headerMemory, false);
            Check(waveInPrepareHeader(input, headerMemory, (uint)headerSize), "准备录音缓冲区"); prepared = true;
            Check(waveInAddBuffer(input, headerMemory, (uint)headerSize), "启动录音缓冲区");
            Check(waveInStart(input), "开始录音"); clock.Start();
        }

        private void OnCallback(IntPtr handle, uint message, IntPtr instance, IntPtr p1, IntPtr p2)
        {
            if (message != DataMessage || p1 == IntPtr.Zero) return;
            try { Header h = (Header)Marshal.PtrToStructure(p1, typeof(Header)); level = h.Recorded == 0 ? 0 : 1; }
            catch { level = 0; }
        }

        public byte[] StopAsWave()
        {
            if (input == IntPtr.Zero) throw new InvalidOperationException("录音没有启动。");
            Check(waveInStop(input), "停止录音"); waveInReset(input); clock.Stop();
            Header header = (Header)Marshal.PtrToStructure(headerMemory, typeof(Header));
            int count = checked((int)Math.Min(header.Recorded, (uint)(MaxSeconds * 32000)));
            if (count < 2048) throw new InvalidDataException("录音太短，请按住录音后完整说一句再停止。");
            byte[] pcm = new byte[count]; Marshal.Copy(sampleMemory, pcm, 0, count);
            return CreateWave(pcm);
        }

        internal static byte[] CreateWave(byte[] pcm)
        {
            if (pcm == null || pcm.Length < 2048 || pcm.Length % 2 != 0) throw new InvalidDataException("PCM audio must be nonempty 16-bit mono samples.");
            int count = pcm.Length;
            byte[] wav = new byte[count + 44];
            using (BinaryWriter writer = new BinaryWriter(new MemoryStream(wav)))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(count + 36); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
                writer.Write((short)2); writer.Write((short)16); writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(count);
                writer.Write(pcm);
            }
            return wav;
        }

        private static void Check(uint code, string operation) { if (code != 0) throw new InvalidOperationException(operation + "失败（音频设备错误 " + code.ToString(CultureInfo.InvariantCulture) + "）。"); }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return; disposed = true;
                if (input != IntPtr.Zero)
                {
                    waveInStop(input); waveInReset(input);
                    if (prepared) waveInUnprepareHeader(input, headerMemory, (uint)headerSize);
                    waveInClose(input); input = IntPtr.Zero;
                }
                if (headerMemory != IntPtr.Zero) { Marshal.FreeHGlobal(headerMemory); headerMemory = IntPtr.Zero; }
                if (sampleMemory != IntPtr.Zero) { Marshal.FreeHGlobal(sampleMemory); sampleMemory = IntPtr.Zero; }
                clock.Stop();
            }
        }
    }
}
