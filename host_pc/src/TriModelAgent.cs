using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MosaicConsole
{
    internal sealed class TriModelMetrics
    {
        public DeviceStatus Status;
        public UInt32 Seconds;

        public static TriModelMetrics Parse(string line)
        {
            if (line == null || !line.StartsWith("METRIC ", StringComparison.Ordinal)) return null;
            Dictionary<string, UInt32> fields = new Dictionary<string, UInt32>(StringComparer.Ordinal);
            foreach (string token in line.Substring(7).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int split = token.IndexOf('=');
                if (split <= 0) return null;
                string name = token.Substring(0, split), raw = token.Substring(split + 1);
                UInt32 value;
                bool valid = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? UInt32.TryParse(raw.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
                    : UInt32.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value);
                if (!valid || fields.ContainsKey(name)) return null;
                fields.Add(name, value);
            }
            foreach (string key in new[] { "v", "cap", "proc", "pub", "hdmi", "fps", "secs", "sel", "bad", "noslot", "state", "cam", "disp", "cycles", "view" })
                if (!fields.ContainsKey(key)) return null;
            if (fields["v"] != 1 || fields["view"] > 1) return null;
            UInt32 fps = fields["fps"];
            return new TriModelMetrics { Seconds = fields["secs"], Status = new DeviceStatus {
                Captured = fields["cap"], Processed = fields["proc"], Published = fields["pub"], HdmiFrames = fields["hdmi"],
                CaptureFps = (byte)fps, ProcessFps = (byte)(fps >> 8), PublishFps = (byte)(fps >> 16), HdmiFps = (byte)(fps >> 24),
                Selected = fields["sel"], Invalid = fields["bad"], NoSlot = fields["noslot"], State = fields["state"],
                CameraSource = fields["cam"], DisplaySource = fields["disp"], LastJobCycles = fields["cycles"], ViewMode = (byte)fields["view"]
            }};
        }
    }

    internal enum TriModelLineKind
    {
        Unknown,
        Ready,
        Ack,
        KeyAck,
        Status,
        Deployed,
        Help,
        Busy,
        Error,
        Fault,
        A2Ack,
        A2Applied,
        A2FramePublished
    }

    internal sealed class TriModelStatus
    {
        public int Phase = -1;
        public int State = -1;
        public int Model = -1;
        public int Epoch = -1;
        public int Pending = -1;
        public UInt32 Source;
        public UInt32 Frames;
        public UInt32 Error;

        public bool IsSwitching { get { return State == 2 || Phase == 2; } }
    }

    internal sealed class TriModelLineEvent
    {
        public TriModelLineKind Kind;
        public string Raw;
        public int Model = -1;
        public int Epoch = -1;
        public int Code;
        public TriModelStatus Status;
    }

    internal sealed class TriModelLineBuffer
    {
        private readonly StringBuilder buffer = new StringBuilder();
        // Firmware PREVIEW uses a 352-byte line buffer; keep bounded headroom.
        private const int MaxLineLength = 512;
        private bool discardUntilNewline;

        public IList<string> Feed(byte[] bytes)
        {
            List<string> lines = new List<string>();
            if (bytes == null || bytes.Length == 0) return lines;
            foreach (byte value in bytes)
            {
                if (value == (byte)'\n')
                {
                    if (discardUntilNewline)
                    {
                        discardUntilNewline = false;
                        buffer.Clear();
                        continue;
                    }
                    string line = buffer.ToString().Trim('\r', ' ', '\t');
                    buffer.Clear();
                    if (line.Length > 0) lines.Add(line);
                }
                else if (!discardUntilNewline && buffer.Length < MaxLineLength) buffer.Append((char)value);
                else if (!discardUntilNewline)
                {
                    buffer.Clear();
                    discardUntilNewline = true;
                }
            }
            return lines;
        }

        public void Clear() { buffer.Clear(); discardUntilNewline = false; }
    }

    internal static class TriModelLineParser
    {
        public static TriModelLineEvent Parse(string line)
        {
            if (String.IsNullOrWhiteSpace(line)) return null;
            string raw = line.Trim();
            TriModelLineEvent result = new TriModelLineEvent { Raw = raw, Kind = TriModelLineKind.Unknown };
            if (Starts(raw, "READY "))
            {
                result.Kind = TriModelLineKind.Ready;
                ReadModelEpoch(raw, result);
            }
            else if (Starts(raw, "ACK "))
            {
                result.Kind = TriModelLineKind.Ack;
                ReadModelEpoch(raw, result);
            }
            else if (Starts(raw, "KEY ACK "))
            {
                result.Kind = TriModelLineKind.KeyAck;
                ReadModelEpoch(raw, result);
            }
            else if (Starts(raw, "DEPLOYED "))
            {
                result.Kind = TriModelLineKind.Deployed;
                ReadModelEpoch(raw, result);
            }
            else if (Starts(raw, "STATUS "))
            {
                result.Kind = TriModelLineKind.Status;
                result.Status = ParseStatus(raw);
                if (result.Status == null) result.Kind = TriModelLineKind.Error;
            }
            else if (Starts(raw, "HELP ")) result.Kind = TriModelLineKind.Help;
            else if (Starts(raw, "A2_ACK ")) { result.Kind = TriModelLineKind.A2Ack; result.Epoch = ReadInt(ReadValue(raw, "epoch"), -1); }
            else if (Starts(raw, "A2_APPLIED ")) { result.Kind = TriModelLineKind.A2Applied; result.Epoch = ReadInt(ReadValue(raw, "epoch"), -1); }
            else if (Starts(raw, "A2_FRAME_PUBLISHED ")) { result.Kind = TriModelLineKind.A2FramePublished; result.Epoch = ReadInt(ReadValue(raw, "epoch"), -1); }
            else if (String.Equals(raw, "ERR busy", StringComparison.OrdinalIgnoreCase) || String.Equals(raw, "KEY ERR busy", StringComparison.OrdinalIgnoreCase)) result.Kind = TriModelLineKind.Busy;
            else if (Starts(raw, "FAULT ") || Starts(raw, "ERR fault") || Starts(raw, "KEY ERR fault")) result.Kind = TriModelLineKind.Fault;
            else if (Starts(raw, "ERR "))
            {
                result.Kind = TriModelLineKind.Error;
                result.Code = ReadInt(ReadValue(raw, "code"), 0);
                ReadModelEpoch(raw, result);
            }
            return result;
        }

        public static TriModelStatus ParseStatus(string line)
        {
            if (!Starts(line, "STATUS ")) return null;
            Dictionary<string, string> values = Values(line.Substring(7));
            if (!values.ContainsKey("phase") || !values.ContainsKey("state") ||
                !values.ContainsKey("model") || !values.ContainsKey("epoch") || !values.ContainsKey("frames")) return null;
            TriModelStatus status = new TriModelStatus();
            status.Phase = ReadInt(Get(values, "phase"), -1);
            status.State = ReadInt(Get(values, "state"), -1);
            status.Model = ReadModel(Get(values, "model"));
            status.Epoch = ReadInt(Get(values, "epoch"), -1);
            status.Pending = ReadModel(Get(values, "pending"));
            status.Source = ReadUInt(Get(values, "source"), 0);
            status.Frames = ReadUInt(Get(values, "frames"), 0);
            status.Error = ReadUInt(Get(values, "error"), 0);
            return status;
        }

        private static void ReadModelEpoch(string line, TriModelLineEvent result)
        {
            result.Model = ReadModel(ReadValue(line, "model"));
            result.Epoch = ReadInt(ReadValue(line, "epoch"), -1);
        }

        private static Dictionary<string, string> Values(string text)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] tokens = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in tokens)
            {
                int split = token.IndexOf('=');
                if (split > 0) result[token.Substring(0, split)] = token.Substring(split + 1);
            }
            return result;
        }

        private static string Get(Dictionary<string, string> values, string key)
        {
            string value;
            return values.TryGetValue(key, out value) ? value : null;
        }

        private static string ReadValue(string line, string key)
        {
            return Get(Values(line), key);
        }

        private static int ReadModel(string value)
        {
            if (String.IsNullOrEmpty(value) || String.Equals(value, "none", StringComparison.OrdinalIgnoreCase)) return -1;
            return ReadInt(value, -1);
        }

        private static int ReadInt(string value, int fallback)
        {
            int result;
            return Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? result : fallback;
        }

        private static UInt32 ReadUInt(string value, UInt32 fallback)
        {
            if (String.IsNullOrEmpty(value)) return fallback;
            UInt32 result;
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && UInt32.TryParse(value.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result)) return result;
            return UInt32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) ? result : fallback;
        }

        private static bool Starts(string value, string prefix)
        {
            return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal enum TriAgentIntentKind
    {
        Unknown,
        SelectModel,
        QueryStatus,
        QueryCapabilities,
        SelectView,
        Undo
    }

    internal sealed class TriAgentIntent
    {
        public TriAgentIntentKind Kind;
        public int Model = -1;
        public int ViewMode = -1;
        public string Explanation;
    }

    internal static class TriAgentInterpreter
    {
        public static TriAgentIntent Interpret(string input, int previousModel)
        {
            string text = (input ?? String.Empty).Trim().ToLowerInvariant();
            if (text.Length == 0) return Unknown("请先说出或输入需求，例如“切换到水墨”。");

            if (ContainsAny(text, "不要", "别切换", "不切换", "取消切换", "停止切换", "别用"))
                return Unknown("检测到否定或取消表达，本次不会发送板端命令。请重新明确提出要执行的操作。");

            if(ContainsAny(text,"退出原画","退出原图","关闭原画","恢复风格画面","返回风格画面","切回风格画面","特效画面"))
                return new TriAgentIntent {Kind=TriAgentIntentKind.SelectView,ViewMode=0,Explanation="恢复之前选择的风格画面。"};
            int rawAt=-1,modelAt=-1;
            foreach(string name in new[]{"原画","原始画面","原图","摄像头画面","720p","720 p"})rawAt=Math.Max(rawAt,text.LastIndexOf(name,StringComparison.Ordinal));
            foreach(string name in new[]{"漫画","卡通","水墨","马赛克","grid80","a2"})modelAt=Math.Max(modelAt,text.LastIndexOf(name,StringComparison.Ordinal));
            if(rawAt>=0 && rawAt>modelAt && !ContainsAny(text,"亮度","对比度","饱和度","调亮","调暗","亮一点","暗一点"))
                return new TriAgentIntent {Kind=TriAgentIntentKind.SelectView,ViewMode=1,Explanation="切换到原画1280×720通路，目标30帧；实际帧率以遥测为准。"};

            if (ContainsAny(text, "撤销", "恢复上一", "恢复之前", "上一个配置", "返回上一"))
            {
                if (previousModel < 0) return Unknown("还没有可恢复的上一份已生效配置。");
                return new TriAgentIntent { Kind = TriAgentIntentKind.Undo, Model = previousModel, Explanation = "恢复上一份已记录的模型配置。" };
            }
            if (ContainsAny(text, "能做什么", "可以做什么", "支持什么", "支持哪些", "能力", "帮助"))
                return new TriAgentIntent { Kind = TriAgentIntentKind.QueryCapabilities, Explanation = "查询板端当前能力和可用模型。" };
            if (ContainsAny(text, "当前模型", "现在是什么", "正在运行", "运行哪个", "设备状态", "状态"))
                return new TriAgentIntent { Kind = TriAgentIntentKind.QueryStatus, Explanation = "查询板端当前模型、epoch、任务状态和帧计数。" };

            if (ContainsAny(text, "调节", "调整", "更浓", "更淡", "强度", "参数", "亮度", "对比度", "饱和度", "混合", "比例", "权重", "训练", "生成", "自定义"))
                return Unknown("当前板端没有开放强度、颜色、权重或网络生成控制；本次不发送命令。请只选择已验证模型。 ");

            int model = FindModel(text);
            if (model >= 0)
            {
                string name = ModelName(model);
                return new TriAgentIntent { Kind = TriAgentIntentKind.SelectModel, Model = model, Explanation = "准备切换到" + name + "。" };
            }
            return Unknown("可以选择原画720P、水墨风格、马赛克风格、漫画风格，或查询状态、查询能力和撤销。");
        }

        public static string ModelName(int model)
        {
            return model == 0 ? "水墨风格" : model == 1 ? "马赛克风格" : model == 2 ? "漫画风格" : "未知模型";
        }

        private static int FindModel(string text)
        {
            if (ContainsAny(text, "水墨", "国画", "ink")) return 0;
            if (ContainsAny(text, "grid80", "grid 80", "马赛克", "彩色网格")) return 1;
            if (ContainsAny(text, "漫画", "卡通", "a2", "a 2")) return 2;
            return -1;
        }

        private static bool ContainsAny(string text, params string[] values)
        {
            return values.Any(text.Contains);
        }

        private static TriAgentIntent Unknown(string explanation)
        {
            return new TriAgentIntent { Kind = TriAgentIntentKind.Unknown, Explanation = explanation };
        }
    }
}
