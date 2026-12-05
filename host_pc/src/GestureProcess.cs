using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MosaicConsole
{
    internal sealed class GestureObservation
    {
        internal GesturePose Pose;
        internal long Timestamp;
        internal DateTime CapturedUtc;
    }

    // Latest-value slots prevent UI delays from replaying old camera results.
    internal sealed class GestureProcess : IDisposable
    {
        private readonly Process process;
        private readonly object sync = new object();
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 400000 };
        private GestureObservation observation;
        private Bitmap preview;
        private string status;
        private bool statusError;
        private volatile bool disposed;
        private string lastError;

        private GestureProcess(Process process)
        {
            this.process = process;
            process.OutputDataReceived += OnOutput;
            process.ErrorDataReceived += OnError;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        internal static GestureProcess Start(string python, string worker, string model, int camera)
        {
            if (!File.Exists(python)) throw new FileNotFoundException("未找到本地 Python 环境。", python);
            if (!File.Exists(worker)) throw new FileNotFoundException("未找到手势识别程序。", worker);
            if (!File.Exists(model)) throw new FileNotFoundException("未找到手部关键点模型。", model);
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = python,
                Arguments = "-u -X utf8 " + Quote(worker) + " --device " + camera.ToString(CultureInfo.InvariantCulture) + " --model " + Quote(model),
                WorkingDirectory = Path.GetDirectoryName(worker),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
            };
            start.EnvironmentVariables["PYTHONUTF8"] = "1";
            Process child = Process.Start(start);
            if (child == null) throw new InvalidOperationException("无法启动本地识别进程。");
            return new GestureProcess(child);
        }

        internal bool HasExited { get { try { return process.HasExited; } catch { return true; } } }
        internal string ExitDescription
        {
            get { lock (sync) { return lastError ?? "本地识别进程已退出，请重新启动。"; } }
        }
        internal GestureObservation TakeObservation()
        { lock (sync) { GestureObservation result = observation; observation = null; return result; } }
        internal Bitmap TakePreview()
        { lock (sync) { Bitmap result = preview; preview = null; return result; } }
        internal bool TakeStatus(out string message, out bool error)
        { lock (sync) { message = status; error = statusError; status = null; return message != null; } }

        private void OnOutput(object sender, DataReceivedEventArgs args)
        {
            if (args.Data == null || disposed || args.Data.Length > 400000) return;
            try
            {
                Dictionary<string, object> data = serializer.Deserialize<Dictionary<string, object>>(args.Data);
                object raw; if (data == null || !data.TryGetValue("type", out raw)) return;
                string type = Convert.ToString(raw, CultureInfo.InvariantCulture);
                lock (sync)
                {
                    if (disposed) return;
                    if (type == "pose")
                    {
                        object pose, stamp, utc;
                        if (!data.TryGetValue("pose", out pose) || !data.TryGetValue("timestamp", out stamp) || !data.TryGetValue("utc_ms", out utc)) return;
                        long milliseconds, utcMs;
                        if (!Int64.TryParse(Convert.ToString(stamp, CultureInfo.InvariantCulture), out milliseconds)
                            || !Int64.TryParse(Convert.ToString(utc, CultureInfo.InvariantCulture), out utcMs)) return;
                        observation = new GestureObservation { Pose = GesturePoseNames.Parse(Convert.ToString(pose, CultureInfo.InvariantCulture)),
                            Timestamp = milliseconds, CapturedUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(utcMs) };
                    }
                    else if (type == "preview" && data.TryGetValue("jpeg", out raw))
                    {
                        byte[] jpeg = Convert.FromBase64String(Convert.ToString(raw, CultureInfo.InvariantCulture));
                        using (MemoryStream stream = new MemoryStream(jpeg))
                        using (Image image = Image.FromStream(stream))
                        {
                            Bitmap next = new Bitmap(image);
                            if (preview != null) preview.Dispose();
                            preview = next;
                        }
                    }
                    else if (type == "ready") { status = "本地识别已就绪。先移开手，再保持手势约 0.6 秒。"; statusError = false; }
                    else if (type == "error" && data.TryGetValue("message", out raw))
                    { lastError = status = Convert.ToString(raw, CultureInfo.InvariantCulture); statusError = true; observation = null; }
                }
            }
            catch (Exception error)
            { lock (sync) { status = "识别数据无效：" + error.Message; statusError = true; observation = null; } }
        }

        private void OnError(object sender, DataReceivedEventArgs args)
        {
            if (args.Data == null || disposed) return;
            if (args.Data.Contains("Traceback") || args.Data.Contains("Error:"))
                lock (sync) { lastError = args.Data.Substring(0, Math.Min(args.Data.Length, 600)); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                if (!process.HasExited)
                {
                    try { process.StandardInput.WriteLine("STOP"); process.StandardInput.Flush(); } catch (IOException) { }
                    if (!process.WaitForExit(800)) { process.Kill(); process.WaitForExit(1000); }
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            process.OutputDataReceived -= OnOutput; process.ErrorDataReceived -= OnError;
            process.Dispose();
            lock (sync) { if (preview != null) preview.Dispose(); preview = null; observation = null; }
        }

        // Validated file paths cannot contain a quote and never end with a separator.
        private static string Quote(string value) { return "\"" + value + "\""; }
    }
}

