using System;
using System.Drawing;
using System.Speech.Recognition;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace MosaicConsole
{
 internal sealed partial class GridAiForm
 {
  internal const float AutomaticSpeechConfidence=0.65f;
  readonly Button voice=new Button{Text="语音提需求",AutoSize=true};
  readonly ProgressBar voiceLevel=new ProgressBar{Width=80,Height=20,Maximum=100,Margin=new Padding(6,6,6,3)};
  readonly Label voiceStatus=new Label{Text="语音：未启动",AutoSize=true,MaximumSize=new Size(540,36),Margin=new Padding(3,6,3,3)};
  SpeechRecognitionEngine voiceEngine;int voiceAudio,voicePeak,voiceTicket;
  MicrophoneInput voiceMicrophone;bool voiceDecoding;int voiceDecodeTicket;
  CloudVoiceSession localVoice;
  Control BuildSpeechBar()
  {
   FlowLayoutPanel row=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
   Button microphone=new Button{Text="麦克风设置",AutoSize=true};
   microphone.Click+=delegate{StopVoiceInput();if(beforeListen!=null)beforeListen();using(SpeechSettingsForm dialog=new SpeechSettingsForm())dialog.ShowDialog(this);RefreshState();};
   Button service=new Button{Text="识别设置",AutoSize=true};
   service.Click+=delegate{StopVoiceInput();SpeechServiceSettings.ShowDialog(this);RefreshState();};
   row.Controls.AddRange(new Control[]{voice,service,microphone,voiceLevel,voiceStatus});voice.Click+=delegate{ToggleVoice();};return row;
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

  void VoiceUi(object source,Action action)
  {
   if(IsDisposed||Disposing||!IsHandleCreated)return;
   try{BeginInvoke(new Action(delegate{if(!IsDisposed&&!Disposing&&Visible&&Object.ReferenceEquals(source,voiceEngine))action();}));}
   catch(InvalidOperationException){}
  }
  void VoiceAudio(object sender,AudioLevelUpdatedEventArgs e)
  {if(!Object.ReferenceEquals(sender,voiceEngine))return;Interlocked.Exchange(ref voiceAudio,e.AudioLevel);if(e.AudioLevel>voicePeak)Interlocked.Exchange(ref voicePeak,e.AudioLevel);}
  void UpdateVoiceMeter(){voiceLevel.Value=localVoice!=null?localVoice.Level:voiceEngine==null?0:Math.Max(0,Math.Min(100,Interlocked.CompareExchange(ref voiceAudio,0,0)));if(localVoice!=null&&localVoice.Decoding){voice.Text="取消识别";voiceStatus.Text="正在进行阿里云百炼中文转写…";}}
  void VoiceRecognized(object sender,SpeechRecognizedEventArgs e)
  {ProcessVoiceResult(sender,e.Result,false);}
  void ProcessVoiceResult(object sender,RecognitionResult result,bool rejected)
  {
   if(!Object.ReferenceEquals(sender,voiceEngine))return;
   CapturedSpeech capture;
   try{capture=CapturedSpeech.FromResult(result,rejected);}catch(Exception error){VoiceUi(sender,delegate{StopVoiceInput();voiceStatus.Text=error.Message;RefreshState();});return;}
   VoiceUi(sender,async delegate{
    bool unchanged=voiceTicket==revision;StopVoiceInput();if(!unchanged){voiceStatus.Text="识别期间输入或模式改变，本次不发送。";RefreshState();return;}
    if(!LocalSpeechDecoder.Available){if(capture.Rejected){voiceStatus.Text="听到了声音，但未辨认清楚；未调用 AI。";RefreshState();return;}await SubmitVoice(capture.WindowsText,capture.WindowsConfidence);return;}
    int ticket=voiceDecodeTicket,inputRevision=revision;voiceDecoding=true;voice.Text="取消识别";voiceStatus.Text="正在进行阿里云百炼中文转写…";RefreshState();
    try{DecodedSpeech decoded=await LocalSpeechDecoder.DecodeAsync(capture);
     if(IsDisposed||Disposing||!Visible||ticket!=voiceDecodeTicket)return;voiceDecoding=false;
     if(revision!=inputRevision){voiceStatus.Text="识别期间输入或模式改变，本次不发送。";return;}await SubmitDecodedVoice(decoded);
    }catch(Exception error){if(!IsDisposed&&ticket==voiceDecodeTicket){voiceDecoding=false;voiceStatus.Text=error.Message;}}
    finally{if(!IsDisposed&&ticket==voiceDecodeTicket){voiceDecoding=false;voice.Text="语音提需求";RefreshState();}}
   });
  }
  void VoiceRejected(object sender,SpeechRecognitionRejectedEventArgs e)
  {ProcessVoiceResult(sender,e.Result,true);}
  void VoiceCompleted(object sender,RecognizeCompletedEventArgs e)
  {VoiceUi(sender,delegate{int peak=voicePeak;StopVoiceInput();voiceStatus.Text=e.Error!=null?"识别失败："+e.Error.Message:peak<2?"未检测到音量，请检查默认麦克风和权限。":"未识别到完整句子，请再试一次。";RefreshState();});}
  internal Task SubmitVoice(string text,float confidence){return SubmitVoiceCore(text,confidence,false);}
  internal async Task SubmitDecodedVoice(DecodedSpeech decoded){await SubmitVoiceCore(decoded.Text,decoded.Confidence??float.NaN,decoded.Usable&&decoded.Engine=="SenseVoice");if(!IsDisposed&&decoded.RawText!=null&&decoded.RawText!=decoded.Text)voiceStatus.Text="已按画风术语校正；原转写："+decoded.RawText;}
  async Task SubmitVoiceCore(string text,float confidence,bool neural)
  {
   if(IsDisposed||Disposing||!Visible||requesting||executing)return;
   StopVoiceInput();SetInput(text??String.Empty);
   voiceStatus.Text=neural?"SenseVoice 已识别，文字已填入。":String.Format("识别置信度 {0:P0}；文字已填入。",confidence);
   if(String.IsNullOrWhiteSpace(text)||(!neural&&(float.IsNaN(confidence)||float.IsInfinity(confidence)||confidence<AutomaticSpeechConfidence)))
   {voiceStatus.Text=float.IsNaN(confidence)||float.IsInfinity(confidence)?"未识别到有效文字；未调用 DeepSeek，请重新说话。":String.Format("识别把握不足（{0:P0}）：核对文字后点 DeepSeek 生成；未自动发送。",confidence);RefreshState();return;}
   await Generate();
  }
  internal void StopVoiceInput()
  {
   voiceDecodeTicket++;voiceDecoding=false;if(voiceMicrophone!=null){voiceMicrophone.Dispose();voiceMicrophone=null;}
   if(localVoice!=null){localVoice.Dispose();localVoice=null;}
   SpeechRecognitionEngine engine=voiceEngine;voiceEngine=null;
   if(engine!=null){engine.SpeechRecognized-=VoiceRecognized;engine.SpeechRecognitionRejected-=VoiceRejected;engine.AudioLevelUpdated-=VoiceAudio;engine.RecognizeCompleted-=VoiceCompleted;try{engine.RecognizeAsyncCancel();}catch(InvalidOperationException){}engine.Dispose();}
   voiceAudio=0;if(!voice.IsDisposed)voice.Text="语音提需求";if(!voiceLevel.IsDisposed)voiceLevel.Value=0;
  }
  protected override void Dispose(bool disposing)
  {if(disposing){revision++;StopVoiceInput();timer.Dispose();}base.Dispose(disposing);}
 }
}
