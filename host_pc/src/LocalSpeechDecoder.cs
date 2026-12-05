using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Speech.Recognition;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MosaicConsole
{
    internal sealed class CapturedSpeech
    {
        internal string WindowsText;
        internal float WindowsConfidence;
        internal bool Rejected;
        internal byte[] Wave;
        internal static CapturedSpeech FromResult(RecognitionResult result, bool rejected)
        {
            CapturedSpeech capture = new CapturedSpeech { WindowsText = result == null ? String.Empty : result.Text,
                WindowsConfidence = result == null ? 0 : result.Confidence, Rejected = rejected };
            if (result != null && result.Audio != null)
                using (MemoryStream stream = new MemoryStream()) { result.Audio.WriteToWaveStream(stream); capture.Wave = stream.ToArray(); }
            return capture;
        }
    }

    internal sealed class DecodedSpeech
    {
        internal string Text, RawText, Engine;
        internal float? Confidence;
        internal bool Usable;
        internal string Description { get { return Confidence.HasValue ? String.Format("Windows 识别置信度 {0:P0}", Confidence.Value) : "SenseVoice 本地中文识别"; } }
    }

    internal static class LocalSpeechDecoder
    {
        private static readonly object DecodeGate = new object();
        internal static string Root { get { return Environment.GetEnvironmentVariable("MOSAIC_SPEECH_ROOT") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "speech"); } }
        internal static bool Available { get { return File.Exists(Path.Combine(Root,"bin","sherpa-onnx-offline.exe")) && File.Exists(Path.Combine(Root,"model","model.int8.onnx")) && File.Exists(Path.Combine(Root,"model","tokens.txt")); } }
        internal static Task<DecodedSpeech> DecodeAsync(CapturedSpeech capture)
        { return Task.Run(() => Decode(capture)); }

        internal static DecodedSpeech Decode(CapturedSpeech capture)
        {
            if (!Available && capture.WindowsText == null && capture.Wave != null) {
                RecognizerInfo recognizer = SpeechInput.FindChineseRecognizer();
                if (recognizer == null) throw new IOException("缺少本地中文语音模型和 Windows 中文识别器。");
                using (SpeechRecognitionEngine engine = SpeechInput.CreateEngine(recognizer))
                using (MemoryStream input = new MemoryStream(capture.Wave)) {
                    engine.SetInputToWaveStream(input); RecognitionResult result = engine.Recognize(TimeSpan.FromSeconds(30));
                    return new DecodedSpeech { Text = result == null ? String.Empty : result.Text, Engine = "Windows", Confidence = result == null ? 0 : result.Confidence, Usable = result != null };
                }
            }
            if (!Available) return new DecodedSpeech { Text = capture.WindowsText, Confidence = capture.WindowsConfidence,
                Engine = "Windows", Usable = !capture.Rejected && !String.IsNullOrWhiteSpace(capture.WindowsText) };
            if (capture.Wave == null || capture.Wave.Length < 1600)
                throw new InvalidDataException("没有收到可识别的录音，请检查麦克风设置。未调用 DeepSeek。");
            lock (DecodeGate)
            {
                string work = Path.Combine(Root,"scratch"); Directory.CreateDirectory(work);
                string file = Guid.NewGuid().ToString("N") + ".wav", path = Path.Combine(work,file);
                File.WriteAllBytes(path,capture.Wave);
                try
                {
                    ProcessStartInfo info = new ProcessStartInfo {
                        FileName = Path.Combine(Root,"bin","sherpa-onnx-offline.exe"), WorkingDirectory = Root,
                        Arguments = "--tokens=model/tokens.txt --sense-voice-model=model/model.int8.onnx --sense-voice-language=zh --sense-voice-use-itn=1 --num-threads=2 --debug=0 scratch/"+file,
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                    };
                    using (Process process = Process.Start(info))
                    {
                        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
                        if (!process.WaitForExit(45000)) { try { process.Kill(); } catch (InvalidOperationException) { } throw new TimeoutException("本地中文识别超时，请重试；未调用 DeepSeek。"); }
                        Task.WaitAll(output,error);
                        if (process.ExitCode != 0) throw new IOException("本地中文识别程序失败（"+process.ExitCode+"），请检查 speech 目录和音频设备；未调用 DeepSeek。");
                        string text = ParseOutput(output.Result+"\n"+error.Result);
                        return new DecodedSpeech { Text = NormalizeStyleTerms(text), RawText = text, Engine = "SenseVoice", Confidence = null, Usable = !String.IsNullOrWhiteSpace(text) };
                    }
                }
                finally { try { File.Delete(path); } catch (IOException) { } }
            }
        }

        internal static string ParseOutput(string output)
        {
            JavaScriptSerializer json = new JavaScriptSerializer();
            foreach (string line in output.Split(new[] { '\r','\n' },StringSplitOptions.RemoveEmptyEntries))
            {
                string value = line.Trim(); if (!value.StartsWith("{")) continue;
                try {
                    Dictionary<string,object> result = json.Deserialize<Dictionary<string,object>>(value);
                    object text, audioEvent;
                    if (result.TryGetValue("event",out audioEvent) && (string)audioEvent != "<|Speech|>") return String.Empty;
                    if (result.TryGetValue("text",out text) && text is string) return ((string)text).Trim();
                } catch (ArgumentException) { }
            }
            throw new InvalidDataException("本地中文识别未返回有效文字；未调用 DeepSeek。");
        }

        // Only the two named palette presets. Do not guess other words or
        // remove negation; retain the original transcript for visible feedback.
        internal static string NormalizeStyleTerms(string text)
        { return (text ?? String.Empty).Replace("黑白板画", "黑白版画").Replace("蓝金板画", "蓝金版画"); }
    }
}
