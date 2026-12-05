using System;
using System.IO;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed partial class MainForm
    {
        private GestureProcess gestureProcess;
        private readonly GestureDebouncer gestureDebouncer = new GestureDebouncer();
        private readonly Timer gestureTimer = new Timer();
        private int gestureCamera;
        private bool gestureAutomatic = true;
        private bool gesturePlanPending;
        private string gestureDirectory;
        private readonly bool[] gestureModelCapable = new bool[3];

        private string FindGestureDirectory()
        {
            DirectoryInfo current = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int depth = 0; current != null && depth < 4; depth++, current = current.Parent)
            {
                string path = Path.Combine(current.FullName, "gesture");
                if (File.Exists(Path.Combine(path, "gesture_worker.py"))) return path;
            }
            return Path.Combine(hostRoot, "gesture");
        }

        private void ShowGestureControl()
        {
            if (gestureControlForm != null && !gestureControlForm.IsDisposed)
            { gestureControlForm.Show(); gestureControlForm.BringToFront(); return; }
            gestureDirectory = FindGestureDirectory();
            gesturePython = Path.Combine(gestureDirectory, ".venv", "Scripts", "python.exe");
            GestureControlForm window = new GestureControlForm(gestureCamera, gestureAutomatic,
                gesturePython, Path.Combine(gestureDirectory, "Setup-Gesture.ps1"));
            gestureControlForm = window;
            window.StartRequested += StartGesture;
            window.StopRequested += StopGesture;
            window.CameraChanged += delegate(int camera) { gestureCamera = camera; };
            window.AutomaticChanged += delegate(bool automatic)
            {
                gestureAutomatic = automatic;
                gestureDebouncer.RequireRelease();
                CancelGesturePlan();
            };
            window.FormClosed += delegate { StopGesture(); gestureControlForm = null; };
            window.Show(this);
        }

        private void StartGesture(int camera, bool automatic)
        {
            StopGesture();
            gestureCamera = camera; gestureAutomatic = automatic;
            gestureDirectory = FindGestureDirectory();
            gesturePython = Path.Combine(gestureDirectory, ".venv", "Scripts", "python.exe");
            try
            {
                gestureProcess = GestureProcess.Start(gesturePython,
                    Path.Combine(gestureDirectory, "gesture_worker.py"),
                    Path.Combine(gestureDirectory, "models", "hand_landmarker.task"), camera);
                gestureDebouncer.Reset();
                gestureDebouncer.RequireRelease();
                gestureTimer.Interval = 65;
                gestureTimer.Tick -= PollGesture;
                gestureTimer.Tick += PollGesture;
                gestureTimer.Start();
                gestureControlForm.SetRunning(true);
                gestureControlForm.SetStatus("正在加载本地模型，请先将手移出画面。", false);
                AppendLog("[手势] 电脑摄像头 " + camera + " 启动；识别数据仅在电脑本地处理。");
            }
            catch (Exception error)
            {
                StopGesture();
                if (gestureControlForm != null) gestureControlForm.SetStatus(error.Message + " 请先安装本地环境。", true);
                AppendLog("[手势] 启动失败：" + error.Message);
            }
        }

        private void StopGesture()
        {
            gestureTimer.Stop();
            GestureProcess old = gestureProcess; gestureProcess = null;
            if (old != null) old.Dispose();
            gestureDebouncer.Reset();
            CancelGesturePlan();
            if (gestureControlForm != null && !gestureControlForm.IsDisposed)
            {
                gestureControlForm.SetRunning(false);
                gestureControlForm.SetRecognized("未检测到手势");
                gestureControlForm.SetStatus("识别已停止，电脑摄像头已释放。", false);
                gestureControlForm.SetPreview(null);
            }
        }

        private void CancelGesturePlan()
        {
            if (!gesturePlanPending) return;
            gesturePlanPending = false;
            InvalidateAgentPlanOnInputChange();
        }

        private void PollGesture(object sender, EventArgs args)
        {
            GestureProcess worker = gestureProcess;
            if (worker == null || gestureControlForm == null || gestureControlForm.IsDisposed) return;
            string message; bool error;
            if (worker.TakeStatus(out message, out error))
            {
                gestureControlForm.SetStatus(message, error);
                if (error) { gestureDebouncer.RequireRelease(); CancelGesturePlan(); }
            }
            System.Drawing.Bitmap preview = worker.TakePreview();
            if (preview != null) gestureControlForm.SetPreview(preview);
            GestureObservation observation = worker.TakeObservation();
            if (observation != null)
            {
                gestureControlForm.SetRecognized(GesturePoseNames.Display(observation.Pose));
                // Use capture time, never UI processing time, for freshness and dwell.
                double age = (DateTime.UtcNow - observation.CapturedUtc).TotalMilliseconds;
                if (age < -200 || age > 750)
                {
                    gestureDebouncer.RequireRelease();
                    gestureControlForm.SetStatus("识别画面已过期，请移开手后重试。", true);
                    return;
                }
                GesturePose action = gestureDebouncer.Observe(observation.Pose, observation.Timestamp, true);
                if (action != GesturePose.None)
                {
                    string outcome = ApplyGestureAction(action, gestureAutomatic);
                    gestureControlForm.SetStatus(outcome + "；再次操作前请将手移出画面。", false);
                    AppendLog("[手势] " + GesturePoseNames.Display(action) + "：" + outcome);
                }
            }
            if (worker.HasExited)
            {
                string reason = worker.ExitDescription;
                StopGesture();
                if (gestureControlForm != null) gestureControlForm.SetStatus(reason, true);
                AppendLog("[手势] " + reason);
            }
        }

        internal string ApplyGestureAction(GesturePose pose, bool automatic)
        {
            int? model = GestureCommandMap.ModelFor(pose);
            int? view = GestureCommandMap.ViewFor(pose);
            if (!model.HasValue && !view.HasValue) return "不支持的手势，未发送";
            if (downloading || probing || !TriSerialReady()) return "串口未就绪，未发送且不补发";
            if (!protocol3 || !triPreviewCapable) return "等待板端 HELP 模型与原画能力，未发送";
            if (!CanSwitchPreview) return "板端忙碌、异常或回报过期，未发送且不补发";
            if (speechActive || speechDecoding) return "语音交互进行中，未发送";
            if (agentPendingModel >= 0 || agentPendingView >= 0) return "已有待确认方案，手势未覆盖该方案";
            if (model.HasValue && (!gestureModelCapable[model.Value] || (model == 2 && !a2ModelCapable)))
                return "板端未声明该模型命令，未发送";
            // Reuse the same proposal and confirmation path as manual model controls.
            agentInput.Text = model.HasValue ? "切换到" + TriAgentInterpreter.ModelName(model.Value)
                : view.Value == 1 ? "切换到原画" : "恢复风格画面";
            ProposeAgentPlan();
            gesturePlanPending = !automatic;
            if (!automatic) return "方案已生成，请在主窗口点击确认执行";
            ConfirmAgentPlan();
            // A failed write must not leave a hidden gesture proposal to execute later.
            if (agentPendingModel >= 0 || agentPendingView >= 0)
            { agentPendingModel = agentPlanModel = agentPendingView = -1; UpdateAgentAvailability(); }
            return agentStageLabel.Text;
        }

        private void UpdateGestureCapabilities(string line)
        {
            Array.Clear(gestureModelCapable, 0, gestureModelCapable.Length);
            foreach (string field in line.Split(' '))
                if (field.StartsWith("commands=", StringComparison.Ordinal))
                    foreach (string command in field.Substring(9).Split(','))
                        for (int model = 0; model < 3; model++)
                            if (String.Equals(command, new[] { "0:ink", "1:grid80", "2:a2" }[model], StringComparison.OrdinalIgnoreCase))
                                gestureModelCapable[model] = true;
        }
    }
}
