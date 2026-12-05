using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MosaicConsole
{
    internal sealed class A2ParameterPlan
    {
        public const int PaletteBytes = 192;
        public const int ParameterBytes = 196;
        public const int PayloadBytes = 204;
        public const int WireBytes = 421;
        private const string DefaultPaletteBase64 = "Kj1LLj03MTdEMVFgMlRjM1dmNFpqNVNCNlZEOF1HOml5PHCAPm1PP3eIQHRTQX6PQ31XRYRbRi0yR05bSlJeTVZjUVpmW5OfX5ahYTs3YWt3ZJmkZJpoZT03aHN+aJ2maT84bUI5cHyId4SPe6yygUw8ga5zhLO3ilE+irR3jru9lFZAlLx7lp6gl8LCm6KinVtBncJ/oKalpKqntHRQt3hSu31UvL20voBXxsa5z5Ni0tDA15xm3NjF4KZs565x";
        private const string DefaultPaletteSha256 = "443b84513b6a6cdca474074c8a0025a77fa1b051f63e477d6134431bd1d26fd8";
        private static readonly byte[] DefaultPalette = LoadDefaultPalette();

        public int Brightness;
        public int TintR;
        public int TintG;
        public int TintB;
        public int ContrastQ8;
        public int OutlineStrength;
        public int Near;
        public int Strong;
        public string PalettePreset = "original";
        public string Reason;
        public string Json;
        public byte[] Parameters;
        public uint Crc;

        public static A2ParameterPlan Parse(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > 16000)
                throw new InvalidDataException("漫画风格 AI 返回为空或过长。");
            Dictionary<string, object> data = GridPlan.Serializer.DeserializeObject(json) as Dictionary<string, object>;
            if (data == null || (data.Count != 6 && !(data.Count == 7 && data.ContainsKey("palette_preset"))) || !data.ContainsKey("model") || !data.ContainsKey("tint") ||
                !data.ContainsKey("brightness") || !data.ContainsKey("contrast_q8") ||
                !data.ContainsKey("outline_strength") || !data.ContainsKey("reason"))
                throw new InvalidDataException("漫画风格 方案字段不符合协议。");
            if (!(data["model"] is string) || !String.Equals((string)data["model"], "a2", StringComparison.Ordinal))
                throw new InvalidDataException("漫画风格 方案 model 必须为 a2。");
            object[] tint = data["tint"] as object[];
            if (tint == null || tint.Length != 3)
                throw new InvalidDataException("漫画风格 tint 必须包含 r、g、b 三个整数。");
            int brightness = ReadInt(data["brightness"], "brightness");
            int tintR = ReadInt(tint[0], "tint[0]");
            int tintG = ReadInt(tint[1], "tint[1]");
            int tintB = ReadInt(tint[2], "tint[2]");
            int contrast = ReadInt(data["contrast_q8"], "contrast_q8");
            int outline = ReadInt(data["outline_strength"], "outline_strength");
            string reason = data["reason"] as string;
            reason = reason == null ? null : reason.Trim();
            if (String.IsNullOrWhiteSpace(reason) || reason.Length > 600)
                throw new InvalidDataException("漫画风格 缺少有效方案说明。");
            CheckRange(brightness, -32, 32, "brightness");
            CheckRange(tintR, -32, 32, "tint[0]");
            CheckRange(tintG, -32, 32, "tint[1]");
            CheckRange(tintB, -32, 32, "tint[2]");
            CheckRange(contrast, 192, 320, "contrast_q8");
            CheckRange(outline, 0, 4, "outline_strength");
            string preset = data.ContainsKey("palette_preset") ? data["palette_preset"] as string : "original";
            if (preset != "original" && preset != "monochrome" && preset != "blue_gold")
                throw new InvalidDataException("漫画风格 palette_preset 只支持 original、monochrome、blue_gold。");
            A2ParameterPlan plan = new A2ParameterPlan {
                Brightness = brightness, TintR = tintR, TintG = tintG, TintB = tintB,
                ContrastQ8 = contrast, OutlineStrength = outline, PalettePreset = preset, Reason = reason, Json = json
            };
            plan.Parameters = plan.Compile();
            plan.Crc = GridPlan.Checksum(plan.Parameters);
            return plan;
        }

        public static A2ParameterPlan Default()
        {
            return Parse(GridPlan.Serializer.Serialize(new {
                model = "a2", tint = new[] { 0, 0, 0 }, brightness = 0,
                contrast_q8 = 256, outline_strength = 2, reason = "恢复 漫画风格 默认参数"
            }));
        }

        internal static A2ParameterPlan ParseGenerated(string json, A2ParameterPlan context)
        {
            Dictionary<string, object> data = GridPlan.Serializer.DeserializeObject(json) as Dictionary<string, object>;
            if (data != null && !data.ContainsKey("palette_preset") && context.PalettePreset != "original")
            {
                data["palette_preset"] = context.PalettePreset;
                json = GridPlan.Serializer.Serialize(data);
            }
            return Parse(json);
        }

        internal static A2ParameterPlan Preset(string name)
        {
            return Parse(GridPlan.Serializer.Serialize(new {
                model = "a2", tint = new[] { 0, 0, 0 }, brightness = 0,
                contrast_q8 = 256, outline_strength = 2, palette_preset = name,
                reason = name == "monochrome" ? "黑白版画：保留连续明暗层次，只替换模型调色板" :
                    name == "blue_gold" ? "蓝金版画：深蓝暗部与金色亮部的协调配色" : "恢复 漫画风格 原版配色"
            }));
        }

        private byte[] BasePalette()
        {
            byte[] palette = (byte[])DefaultPalette.Clone();
            if (PalettePreset == "original") return palette;
            int[] stops = { 0, 96, 176, 255 };
            int[,] colors = { { 12, 25, 43 }, { 38, 88, 119 }, { 216, 169, 84 }, { 250, 246, 226 } };
            for (int i = 0; i < PaletteBytes; i += 3)
            {
                int y = (77 * DefaultPalette[i] + 150 * DefaultPalette[i + 1] + 29 * DefaultPalette[i + 2] + 128) >> 8;
                for (int c = 0; c < 3; c++)
                {
                    int value = y;
                    if (PalettePreset == "blue_gold")
                    {
                        int k = y <= stops[1] ? 0 : y <= stops[2] ? 1 : 2;
                        int width = stops[k + 1] - stops[k], x = y - stops[k];
                        value = (colors[k, c] * (width - x) + colors[k + 1, c] * x + width / 2) / width;
                    }
                    palette[i + c] = (byte)value;
                }
            }
            return palette;
        }

        public byte[] Compile()
        {
            byte[] result = new byte[ParameterBytes];
            byte[] palette = BasePalette();
            int[] tint = { TintR, TintG, TintB };
            for (int i = 0; i < PaletteBytes; i++)
            {
                int centered = ((int)palette[i] - 128) * ContrastQ8;
                int value = 128 + RneDiv256(centered) + Brightness + tint[i % 3];
                result[i] = (byte)Math.Max(0, Math.Min(255, value));
            }
            int delta = (2 - OutlineStrength) * 512;
            Near = 1935 + delta;
            Strong = 5635 + delta;
            WriteInt16(result, PaletteBytes, Near);
            WriteInt16(result, PaletteBytes + 2, Strong);
            return result;
        }

        public byte[] Packet(uint requestId, uint epoch)
        {
            if (requestId == 0) throw new ArgumentException("漫画风格 request id 不能为 0。", "requestId");
            byte[] payload = new byte[PayloadBytes];
            for (int i = 0; i < 4; i++) {
                payload[i] = (byte)(requestId >> (i * 8));
                payload[4 + i] = (byte)(epoch >> (i * 8));
            }
            Buffer.BlockCopy(Parameters, 0, payload, 8, ParameterBytes);
            string hex = BitConverter.ToString(payload).Replace("-", "").ToLowerInvariant();
            byte[] packet = Encoding.ASCII.GetBytes("@A " + hex + " " + GridPlan.Checksum(payload).ToString("x8") + "\n");
            if (packet.Length != WireBytes) throw new InvalidOperationException("A2 wire length invariant failed.");
            return packet;
        }

        internal static int RneDiv256(int n)
        {
            int q = n / 256;
            int r = n % 256;
            if (r < 0) { q--; r += 256; }
            if (r > 128 || (r == 128 && (q & 1) != 0)) q++;
            return q;
        }

        private static void WriteInt16(byte[] data, int offset, int value)
        {
            if (value < Int16.MinValue || value > Int16.MaxValue) throw new InvalidDataException("漫画风格 门限超出 int16。");
            short signed = (short)value;
            data[offset] = (byte)signed;
            data[offset + 1] = (byte)(signed >> 8);
        }

        private static byte[] LoadDefaultPalette()
        {
            byte[] palette = Convert.FromBase64String(DefaultPaletteBase64);
            if (palette.Length != PaletteBytes) throw new InvalidDataException("漫画风格 默认 palette 长度不正确。");
            using (SHA256 sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(palette)).Replace("-", "").ToLowerInvariant();
                if (!String.Equals(actual, DefaultPaletteSha256, StringComparison.Ordinal)) throw new InvalidDataException("漫画风格 默认 palette 哈希不匹配。");
            }
            return palette;
        }

        private static int ReadInt(object value, string name)
        {
            if (!(value is int)) throw new InvalidDataException(name + " 必须是整数。");
            return (int)value;
        }

        private static void CheckRange(int value, int min, int max, string name)
        {
            if (value < min || value > max) throw new InvalidDataException(name + " 超出范围。");
        }
    }

    internal static class DeepSeekA2Client
    {
        internal static string BuildBody(DeepSeekSettings settings, string input, A2ParameterPlan current)
        {
            if (String.IsNullOrWhiteSpace(input) || input.Length > 4000)
                throw new InvalidOperationException("请输入不超过 4000 字的需求。");
            string system = "You design bounded A2 palette parameters for an FPGA display model. Return one JSON object only. " +
                "Exact keys: model (always a2), tint (three integers [r,g,b]), brightness, contrast_q8, outline_strength, palette_preset, reason (Chinese, 1..600 chars). " +
                "palette_preset is original (original colors), monochrome (black-and-white print with continuous tonal levels), or blue_gold (navy shadows and gold highlights). These are palette styles, not a new neural model or denoising. " +
                "Interpret conversational Chinese by intent: requests to switch to blue-gold print or blue-gold comic styling set palette_preset=blue_gold; black-and-white print/comic requests set monochrome; requests to return to the original style set original. " +
                "For a style-only request, preserve current brightness, tint, contrast_q8 and outline_strength. For '墨色更浓' or '暗部更厚', make only a modest supported brightness/contrast adjustment; change outline_strength only when stronger contours are requested. " +
                "Corner cleanup depends on the installed FPGA candidate and is not reported by protocol 3. Do not claim that it is enabled. This host JSON has no denoising-strength or corner-mode field; do not add a mode or an a2_corner capability requirement. Preserve the supported parameters and explain this boundary when asked. " +
                "A2 has no spatial blur, mosaic block-size, general sensor-noise removal, sharpening or independent comic-filter control. Do not pretend these exist or map blur to larger mosaic blocks; preserve supported settings and state the limitation in reason. " +
                "brightness and every tint component are -32..32. contrast_q8 is 192..320 with default 256. outline_strength is 0..4 with default 2. " +
                "Keep values within these bounds, preserve unspecified values from the current configuration, and explain unsupported requests. " +
                "This controls bounded palette-domain brightness, tint, contrast and candidate outline thresholds only; do not claim independent detail gain, full RGB pixel contrast, training, weights, segmentation, deployment or visual success. " +
                "Never return markdown or additional keys.";
            return GridPlan.Serializer.Serialize(new {
                model = settings.Model,
                messages = new object[] {
                    new { role = "system", content = system },
                    new { role = "user", content = "Current configuration JSON:\n" + current.Json + "\nUser request:\n" + input }
                },
                response_format = new { type = "json_object" }, max_tokens = 1000, stream = false
            });
        }

        internal static string ParseResponse(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > 65536) throw new InvalidDataException("API 返回为空或过长。");
            Dictionary<string, object> root = GridPlan.Serializer.DeserializeObject(json) as Dictionary<string, object>;
            object[] choices = root != null && root.ContainsKey("choices") ? root["choices"] as object[] : null;
            if (choices == null || choices.Length != 1) throw new InvalidDataException("API 未返回单个 漫画风格 方案。");
            Dictionary<string, object> choice = choices[0] as Dictionary<string, object>;
            if (choice == null || !choice.ContainsKey("finish_reason") || Convert.ToString(choice["finish_reason"]) != "stop") throw new InvalidDataException("API 输出未完整结束。");
            Dictionary<string, object> message = choice.ContainsKey("message") ? choice["message"] as Dictionary<string, object> : null;
            if (message == null || !message.ContainsKey("content") || !(message["content"] is string)) throw new InvalidDataException("API 未返回 漫画风格 方案正文。");
            string content = (string)message["content"]; A2ParameterPlan.Parse(content); return content;
        }

        public static string Request(DeepSeekSettings settings, string input, A2ParameterPlan current)
        {
            Uri uri = settings.Validate();
            if (String.IsNullOrWhiteSpace(settings.Key)) throw new InvalidOperationException("请在 API 设置中填写 DeepSeek API Key。");
            byte[] bytes = Encoding.UTF8.GetBytes(BuildBody(settings, input, current));
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "POST"; request.ContentType = "application/json"; request.Timeout = 45000; request.ReadWriteTimeout = 45000;
            request.AllowAutoRedirect = false; request.Headers[HttpRequestHeader.Authorization] = "Bearer " + settings.Key; request.ContentLength = bytes.Length;
            try
            {
                using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    char[] buffer = new char[65537]; int used = 0, count;
                    while (used < buffer.Length && (count = reader.Read(buffer, used, buffer.Length - used)) > 0) used += count;
                    if (used > 65536) throw new InvalidDataException("API 返回过长。");
                    return ParseResponse(new string(buffer, 0, used));
                }
            }
            catch (WebException error)
            {
                HttpWebResponse response = error.Response as HttpWebResponse;
                string status = response == null ? error.Status.ToString() : ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
                if (response != null) response.Dispose();
                throw new InvalidOperationException("DeepSeek 调用失败（" + status + "），请检查网络、密钥、额度和模型名称。");
            }
        }
    }
}
