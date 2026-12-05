using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MosaicConsole
{
    // Neural recognition reads the selected device directly. Windows dictation
    // is not a gate: it must not reject or truncate otherwise usable audio.
    internal sealed class LocalVoiceSession : IDisposable
    {
        private readonly MicrophoneInput microphone;
        private int cancelled, decoding;
        internal bool Decoding { get { return Interlocked.CompareExchange(ref decoding,0,0)!=0; } }
        internal int Level { get { return microphone.Level; } }
        internal LocalVoiceSession() { microphone=SpeechSettingsForm.OpenSelected(); }
        internal Task<DecodedSpeech> RunAsync()
        {
            return Task.Run(()=>{
                byte[] wave=Capture(microphone,()=>Interlocked.CompareExchange(ref cancelled,0,0)!=0);
                microphone.Dispose();
                if(cancelled!=0)throw new OperationCanceledException();
                Interlocked.Exchange(ref decoding,1);
                return LocalSpeechDecoder.Decode(new CapturedSpeech{Wave=wave});
            });
        }
        internal static byte[] Capture(Stream input,Func<bool> cancelled)
        {
            byte[] frame=new byte[3200];int frames=0,silent=0,spoken=0;
            bool started=false;
            using(MemoryStream pcm=new MemoryStream())
            {
                while(frames<250)
                {
                    if(cancelled())throw new OperationCanceledException();
                    int read=0,n;
                    while(read<frame.Length && (n=input.Read(frame,read,frame.Length-read))>0)read+=n;
                    if(cancelled())throw new OperationCanceledException();
                    if(read==0)break;
                    frames++;long squares=0;int peak=0;
                    for(int i=0;i+1<read;i+=2){int v=(short)(frame[i]|frame[i+1]<<8);squares+=(long)v*v;peak=Math.Max(peak,Math.Abs(v));}
                    double rms=Math.Sqrt(squares/Math.Max(1.0,read/2.0));
                    bool speech=rms>=100 && peak>=300;
                    if(speech){started=true;spoken++;silent=0;}else if(started)silent++;
                    pcm.Write(frame,0,read);
                    if(!started&&frames>=80)throw new IOException("未检测到说话声音，请在“麦克风设置”检查所选耳机、音量和静音键。");
                    if(started&&silent>=14)break;
                }
                if(frames>=250)throw new IOException("本次录音超过25秒，请停顿结束后分句重说；本次未提交。");
                if(!started||spoken<2)throw new IOException("未收到完整语音，请对选中的麦克风重新说话。");
                return MakeWave(pcm.ToArray());
            }
        }
        internal static byte[] MakeWave(byte[] pcm)
        {
            using(MemoryStream wave=new MemoryStream())using(BinaryWriter w=new BinaryWriter(wave))
            {
                w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));w.Write(36+pcm.Length);
                w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);w.Write((short)1);
                w.Write(16000);w.Write(32000);w.Write((short)2);w.Write((short)16);
                w.Write(System.Text.Encoding.ASCII.GetBytes("data"));w.Write(pcm.Length);w.Write(pcm);w.Flush();return wave.ToArray();
            }
        }
        public void Dispose(){Interlocked.Exchange(ref cancelled,1);microphone.Dispose();}
    }
}
