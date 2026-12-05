using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MosaicConsole
{
    // The v088 Qwen client is kept byte-for-byte. This adapter only supplies
    // audio from the user's selected microphone instead of the Windows default.
    internal sealed class CloudVoiceSession : IDisposable
    {
        private readonly MicrophoneInput microphone;
        private readonly SpeechServiceSettings settings;
        private int cancelled, finished, decoding, frames;
        internal bool Decoding { get { return Interlocked.CompareExchange(ref decoding, 0, 0) != 0; } }
        internal int Level { get { return microphone.Level; } }
        internal double Seconds { get { return Interlocked.CompareExchange(ref frames, 0, 0) / 10.0; } }

        internal CloudVoiceSession(SpeechServiceSettings config)
        {
            if (config == null || !config.IsConfigured)
                throw new InvalidOperationException("请先在“识别设置”填写百炼语音 API。");
            settings = new SpeechServiceSettings { Endpoint = config.Endpoint, Model = config.Model, Key = config.Key };
            microphone = SpeechSettingsForm.OpenSelected();
        }

        internal void FinishRecording() { Interlocked.Exchange(ref finished, 1); }
        internal Task<DecodedSpeech> RunAsync()
        {
            return Task.Run(async delegate
            {
                byte[] wave = null;
                try
                {
                    try
                    {
                        wave = Capture(microphone, () => cancelled != 0, () => finished != 0,
                            count => Interlocked.Exchange(ref frames, count));
                    }
                    finally { microphone.Dispose(); }
                    if (cancelled != 0) throw new OperationCanceledException();
                    Interlocked.Exchange(ref decoding, 1);
                    string text = await QwenAsrClient.TranscribeAsync(settings, wave);
                    if (cancelled != 0) throw new OperationCanceledException();
                    return new DecodedSpeech { Text = text, RawText = text, Engine = "Qwen", Usable = true };
                }
                finally { if (wave != null) Array.Clear(wave, 0, wave.Length); }
            });
        }

        internal static byte[] Capture(Stream input, Func<bool> cancelled, Func<bool> finished, Action<int> progress)
        {
            byte[] frame = new byte[3200];
            using (MemoryStream pcm = new MemoryStream())
            {
                try
                {
                    for (int count = 0; count < 120 && !finished(); count++)
                    {
                        if (cancelled()) throw new OperationCanceledException();
                        int read = 0, n;
                        while (read < frame.Length && (n = input.Read(frame, read, frame.Length - read)) > 0) read += n;
                        if (cancelled()) throw new OperationCanceledException();
                        if (read == 0) break;
                        pcm.Write(frame, 0, read);
                        if (progress != null) progress(count + 1);
                    }
                    if (cancelled()) throw new OperationCanceledException();
                    byte[] samples = pcm.ToArray();
                    try { return MicrophoneCapture.CreateWave(samples); }
                    finally { Array.Clear(samples, 0, samples.Length); }
                }
                finally
                {
                    Array.Clear(frame, 0, frame.Length);
                    byte[] buffer = pcm.GetBuffer();
                    Array.Clear(buffer, 0, buffer.Length);
                }
            }
        }

        internal static SpeechServiceSettings Configure(System.Windows.Forms.IWin32Window owner)
        {
            SpeechServiceSettings config;
            try { config = SpeechServiceSettings.Load(); } catch { config = new SpeechServiceSettings(); }
            if (!config.IsConfigured)
            {
                if (!SpeechServiceSettings.ShowDialog(owner)) return null;
                config = SpeechServiceSettings.Load();
            }
            return config;
        }

        public void Dispose() { Interlocked.Exchange(ref cancelled, 1); microphone.Dispose(); }
    }
}
