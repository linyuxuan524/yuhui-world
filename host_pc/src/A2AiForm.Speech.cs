using System;
using System.Drawing;
using System.Speech.Recognition;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed partial class A2AiForm
    {
        internal const float AutomaticSpeechConfidence = 0.65f;
        private readonly Button voice = new Button { Text = "语音提需求", AutoSize = true };
        private readonly ProgressBar voiceLevel = new ProgressBar { Width = 80, Height = 20, Maximum = 100, Margin = new Padding(6, 6, 6, 3) };
        private readonly Label voiceStatus = new Label { Text = "语音：未启动", AutoSize = true, MaximumSize = new Size(540, 36), Margin = new Padding(3, 6, 3, 3) };
        private SpeechRecognitionEngine voiceEngine;
        private MicrophoneInput voiceMicrophone;
        private CloudVoiceSession localVoice;
        private bool voiceDecoding;
        private int voiceDecodeTicket;
        private int voiceAudio;
        private int voicePeak;
        private int voiceTicket;

        private Control BuildSpeechBar()
        {
            FlowLayoutPanel row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            Button microphone = new Button { Text = "麦克风设置", AutoSize = true };
            microphone.Click += delegate { StopVoiceInput(); if (beforeListen != null) beforeListen(); using (SpeechSettingsForm settings = new SpeechSettingsForm()) settings.ShowDialog(this); RefreshState(); };
            Button service = new Button { Text = "识别设置", AutoSize = true };
            service.Click += delegate { StopVoiceInput(); SpeechServiceSettings.ShowDialog(this); RefreshState(); };
            row.Controls.AddRange(new Control[] { voice, service, microphone, voiceLevel, voiceStatus });
            voice.Click += delegate { ToggleVoice(); };
            return row;
        }


        private async void ToggleVoice()
        {
            if (localVoice != null)
            {
                if (localVoice.Decoding) { StopVoiceInput(); voiceStatus.Text = "本次识别已取消。"; RefreshState(); }
                else { localVoice.FinishRecording(); voice.Text = "正在转写"; }
                return;
            }
            if (requesting || executing) return;
            CloudVoiceSession session = null;
            try
            {
                if (beforeListen != null) beforeListen();
                StopVoiceInput();
                SpeechServiceSettings config = CloudVoiceSession.Configure(this);
                if (config == null) { voiceStatus.Text = "未配置识别服务，可继续键盘输入。"; return; }
                revision++; proposed = null;
                int inputRevision = revision, ticket = voiceDecodeTicket;
                session = new CloudVoiceSession(config); localVoice = session; voiceDecoding = true;
                voice.Text = "停止并转写"; voiceStatus.Text = "正在录音：" + SpeechSettingsForm.DeviceDescription; RefreshState();
                DecodedSpeech decoded = await session.RunAsync();
                AcceptCloudTranscriptIfCurrent(decoded.Text, ticket, inputRevision);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!IsDisposed && Object.ReferenceEquals(localVoice, session)) voiceStatus.Text = error.Message; }
            finally
            {
                if (session != null) session.Dispose();
                if (!IsDisposed && Object.ReferenceEquals(localVoice, session))
                { localVoice = null; voiceDecoding = false; voice.Text = "语音提需求"; RefreshState(); }
            }
        }

        internal void AcceptCloudTranscript(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new System.IO.InvalidDataException("未收到有效转写文本。");
            StopVoiceInput(); SetInput(text); autoApply.Checked = false;
            voiceStatus.Text = "百炼转写完成，请核对后点 DeepSeek 生成。";
            status.Text = "文字已填入，尚未生成或发送参数。"; RefreshState();
        }

        internal bool AcceptCloudTranscriptIfCurrent(string text, int ticket, int inputRevision)
        {
            if (IsDisposed || Disposing || !Visible || ticket != voiceDecodeTicket) return false;
            if (revision != inputRevision) { voiceStatus.Text = "输入已改变，本次转写未填入。"; return false; }
            AcceptCloudTranscript(text); return true;
        }

        private void VoiceUi(object source, Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate {
                    if (!IsDisposed && !Disposing && Visible && Object.ReferenceEquals(source, voiceEngine)) action();
                }));
            }
            catch (InvalidOperationException) { }
        }

        private void VoiceAudio(object sender, AudioLevelUpdatedEventArgs args)
        {
            if (!Object.ReferenceEquals(sender, voiceEngine)) return;
            Interlocked.Exchange(ref voiceAudio, args.AudioLevel);
            if (args.AudioLevel > voicePeak) Interlocked.Exchange(ref voicePeak, args.AudioLevel);
        }

        private void VoiceDetected(object sender, SpeechDetectedEventArgs args)
        {
            VoiceUi(sender, delegate { voiceStatus.Text = "已检测到声音，正在识别…"; });
        }

        private void UpdateVoiceMeter()
        {
            if (voiceLevel.IsDisposed) return;
            int level = localVoice != null ? localVoice.Level : voiceEngine == null ? 0 : Interlocked.CompareExchange(ref voiceAudio, 0, 0);
            if (localVoice != null && localVoice.Decoding) { voice.Text = "取消识别"; voiceStatus.Text = "正在进行阿里云百炼中文转写…"; }
            voiceLevel.Value = Math.Max(0, Math.Min(100, level));
        }

        private void VoiceRecognized(object sender, SpeechRecognizedEventArgs args)
        {
            ProcessVoiceResult(sender, args.Result, false);
        }

        private void ProcessVoiceResult(object sender, RecognitionResult result, bool rejected)
        {
            if (!Object.ReferenceEquals(sender, voiceEngine)) return;
            CapturedSpeech capture;
            try { capture = CapturedSpeech.FromResult(result, rejected); }
            catch (Exception error) { VoiceUi(sender, delegate { StopVoiceInput(); voiceStatus.Text = error.Message; RefreshState(); }); return; }
            VoiceUi(sender, async delegate {
                bool unchanged = voiceTicket == revision;
                StopVoiceInput();
                if (!unchanged)
                {
                    voiceStatus.Text = "识别期间输入已改变，本次语音未提交。";
                    RefreshState();
                    return;
                }
                if (!LocalSpeechDecoder.Available) {
                    if (capture.Rejected) { voiceStatus.Text = "听到了声音，但未辨认清楚；未调用 DeepSeek。"; RefreshState(); return; }
                    await SubmitVoice(capture.WindowsText, capture.WindowsConfidence); return;
                }
                int ticket = voiceDecodeTicket, inputRevision = revision;
                voiceDecoding = true; voice.Text = "取消识别"; voiceStatus.Text = "正在进行阿里云百炼中文转写…"; RefreshState();
                try {
                    DecodedSpeech decoded = await LocalSpeechDecoder.DecodeAsync(capture);
                    if (IsDisposed || Disposing || !Visible || ticket != voiceDecodeTicket) return;
                    voiceDecoding = false;
                    if (revision != inputRevision) { voiceStatus.Text = "识别期间输入已改变，本次未提交。"; return; }
                    await SubmitDecodedVoice(decoded);
                } catch (Exception error) { if (!IsDisposed && ticket == voiceDecodeTicket) { voiceDecoding = false; voiceStatus.Text = error.Message; } }
                finally { if (!IsDisposed && ticket == voiceDecodeTicket) { voiceDecoding = false; voice.Text = "语音提需求"; RefreshState(); } }
            });
        }

        private void VoiceRejected(object sender, SpeechRecognitionRejectedEventArgs args)
        {
            ProcessVoiceResult(sender, args.Result, true);
        }

        private void VoiceCompleted(object sender, RecognizeCompletedEventArgs args)
        {
            VoiceUi(sender, delegate {
                int peak = voicePeak;
                StopVoiceInput();
                voiceStatus.Text = args.Error != null ? "语音识别失败：" + args.Error.Message :
                    peak < 2 ? "未检测到音量，请检查默认麦克风和权限。" : "没有识别到完整句子，请重试。";
                RefreshState();
            });
        }

        internal void StopVoiceInput()
        {
            voiceDecodeTicket++; voiceDecoding = false;
            if (localVoice != null) { localVoice.Dispose(); localVoice = null; }
            if (voiceMicrophone != null) { voiceMicrophone.Dispose(); voiceMicrophone = null; }
            SpeechRecognitionEngine engine = voiceEngine;
            voiceEngine = null;
            if (engine != null)
            {
                engine.SpeechRecognized -= VoiceRecognized;
                engine.SpeechRecognitionRejected -= VoiceRejected;
                engine.SpeechDetected -= VoiceDetected;
                engine.AudioLevelUpdated -= VoiceAudio;
                engine.RecognizeCompleted -= VoiceCompleted;
                try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
                engine.Dispose();
            }
            voiceAudio = 0;
            if (!voice.IsDisposed) voice.Text = "语音提需求";
            if (!voiceLevel.IsDisposed) voiceLevel.Value = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                revision++;
                StopVoiceInput();
                timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
