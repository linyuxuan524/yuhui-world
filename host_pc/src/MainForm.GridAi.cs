using System;
using System.Collections.Generic;
using System.Globalization;

namespace MosaicConsole
{
    internal sealed partial class MainForm
    {
        private GridAiForm gridAiForm;
        private GridAiForm inkAiForm;
        private A2AiForm a2AiForm;
        private bool protocol3;
        private bool gridMapCapable;
        private bool inkToneCapable;
        private bool a2ModelCapable;
        private bool a2Capable;
        private uint gridConfigId, gridMapCrc;
        private uint inkConfigId, inkToneCrc;
        private uint a2ConfigId, a2Crc;
        private DateTime lastInkStatusAt = DateTime.MinValue;
        private DateTime lastA2StatusAt = DateTime.MinValue;

        private void OpenInkAi()
        {
            StopSpeech();
            if (a2AiForm != null) a2AiForm.StopVoiceInput();
            if (gridAiForm != null) gridAiForm.StopVoiceInput();
            if (inkAiForm == null || inkAiForm.IsDisposed) inkAiForm = new GridAiForm(GetInkBoardState, SendInkPacket, StopSpeech, null, true);
            if (!String.IsNullOrWhiteSpace(agentInput.Text)) inkAiForm.SetInput(agentInput.Text);
            inkAiForm.Show(this); inkAiForm.BringToFront();
            if (TriSerialReady()) { SendTriByte('h'); SendTriByte('s'); }
        }

        private GridBoardState GetInkBoardState()
        {
            GridBoardState state = GetGridBoardState();
            state.Capable = inkToneCapable; state.ConfigId = inkConfigId; state.MapCrc = inkToneCrc;
            state.Fresh = state.Fresh && (DateTime.Now - lastInkStatusAt).TotalSeconds <= 2.5;
            state.Busy = IsParameterBusy(); return state;
        }

        private void SendInkPacket(byte[] packet)
        {
            if (!inkToneCapable) throw new InvalidOperationException("板端未声明水墨曲线能力，请先加载配套位流和固件。");
            SendTriPacket(packet, "[AI 水墨]");
        }

        private void OpenGridAi()
        {
            StopSpeech();
            if (a2AiForm != null) a2AiForm.StopVoiceInput();
            if (inkAiForm != null) inkAiForm.StopVoiceInput();
            if (gridAiForm == null || gridAiForm.IsDisposed) gridAiForm = new GridAiForm(GetGridBoardState, SendGridPacket, StopSpeech);
            if (!String.IsNullOrWhiteSpace(agentInput.Text)) gridAiForm.SetInput(agentInput.Text);
            gridAiForm.Show(this); gridAiForm.BringToFront();
            if (TriSerialReady()) SendTriByte('h');
        }

        private void OpenA2Ai()
        {
            StopSpeech();
            if (gridAiForm != null) gridAiForm.StopVoiceInput();
            if (inkAiForm != null) inkAiForm.StopVoiceInput();
            if (a2AiForm == null || a2AiForm.IsDisposed) a2AiForm = new A2AiForm(GetA2BoardState, SendA2Packet, StopSpeech);
            if (!String.IsNullOrWhiteSpace(agentInput.Text)) a2AiForm.SetInput(agentInput.Text);
            a2AiForm.Show(this); a2AiForm.BringToFront();
            if (TriSerialReady()) { SendTriByte('h'); SendTriByte('s'); }
        }

        private GridBoardState GetGridBoardState()
        {
            return new GridBoardState { Connected = TriSerialReady(), Capable = gridMapCapable,
                Fresh = triStatus != null && (DateTime.Now - lastTriStatusAt).TotalSeconds <= 2.5,
                Busy = IsParameterBusy(), Model = triCurrentModel, Epoch = triStatus == null ? -1 : triStatus.Epoch,
                ConfigId = gridConfigId, MapCrc = gridMapCrc };
        }

        private GridBoardState GetA2BoardState()
        {
            GridBoardState state = GetGridBoardState(); state.Capable = a2Capable; state.ConfigId = a2ConfigId; state.MapCrc = a2Crc;
            state.Fresh = state.Fresh && lastA2StatusAt != DateTime.MinValue && (DateTime.Now - lastA2StatusAt).TotalSeconds <= 2.5;
            state.Busy = IsParameterBusy(); return state;
        }

        private bool IsParameterBusy()
        {
            return PreviewParameterBusy || (triStatus != null && (triStatus.IsSwitching || triStatus.State == 3 || triStatus.Phase == 255 || triStatus.Pending >= 0))
                || agentAwaitingDeploy || (gridAiForm != null && gridAiForm.Executing) || (inkAiForm != null && inkAiForm.Executing) || (a2AiForm != null && a2AiForm.Executing);
        }

        private void SendGridPacket(byte[] packet)
        {
            if (!gridMapCapable) throw new InvalidOperationException("板端未声明网格参数能力。");
            SendTriPacket(packet, "[马赛克风格]");
        }

        private void SendA2Packet(byte[] packet)
        {
            if (!a2Capable) throw new InvalidOperationException("板端未声明 漫画风格 参数能力。");
            SendTriPacket(packet, "[AI A2]");
        }

        private void SendTriPacket(byte[] packet, string label)
        {
            lock (serialLock)
            {
                if (serial == null || !serial.IsOpen || !serialUsesTriProtocol) throw new InvalidOperationException("串口未连接。");
                serial.Write(packet, 0, packet.Length);
            }
            AppendLog(label + " 已发送参数包，" + packet.Length + " 字节。");
        }

        private void ReceiveGridLine(string line)
        {
            if (line.StartsWith("READY ", StringComparison.OrdinalIgnoreCase)) { ResetGridConnection(); if (TriSerialReady()) SendTriByte('h'); }
            if (line.StartsWith("HELP ", StringComparison.OrdinalIgnoreCase)) UpdateCapabilities(line);
            if (line.StartsWith("INK_APPLIED ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("INK_FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("CONFIG_APPLIED ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("A2_APPLIED ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("A2_FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase))
            {
                lastTriStatusAt = DateTime.MinValue; lastInkStatusAt = DateTime.MinValue; lastA2StatusAt = DateTime.MinValue;
                if ((line.StartsWith("INK_FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("A2_FRAME_PUBLISHED ", StringComparison.OrdinalIgnoreCase)) && TriSerialReady()) SendTriByte('s');
            }
            if (line.StartsWith("INK_STATUS ", StringComparison.OrdinalIgnoreCase))
            {
                Dictionary<string, string> fields = GridAiForm.ParseFields(line); uint id, crc;
                if (fields.ContainsKey("cfg") && fields.ContainsKey("crc") && UInt32.TryParse(fields["cfg"], out id) && UInt32.TryParse(fields["crc"].Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out crc)) { inkConfigId = id; inkToneCrc = crc; lastInkStatusAt = DateTime.Now; }
            }
            if (line.StartsWith("A2_STATUS ", StringComparison.OrdinalIgnoreCase))
            {
                Dictionary<string, string> fields = GridAiForm.ParseFields(line); uint id, crc;
                string idText = fields.ContainsKey("cfg") ? fields["cfg"] : fields.ContainsKey("id") ? fields["id"] : null;
                string crcText = fields.ContainsKey("crc") ? fields["crc"] : null;
                if (idText != null && crcText != null && UInt32.TryParse(idText, out id) && UInt32.TryParse(crcText.Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out crc)) { a2ConfigId = id; a2Crc = crc; lastA2StatusAt = DateTime.Now; }
            }
            if (line.StartsWith("STATUS ", StringComparison.OrdinalIgnoreCase))
            {
                lastInkStatusAt = DateTime.MinValue;
                Dictionary<string, string> fields = GridAiForm.ParseFields(line); gridConfigId = 0; gridMapCrc = 0; uint parsed;
                if (fields.ContainsKey("cfg")) UInt32.TryParse(fields["cfg"], out gridConfigId);
                if (fields.ContainsKey("map_crc")) UInt32.TryParse(fields["map_crc"].Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out gridMapCrc);
                if (fields.ContainsKey("a2_cfg") && UInt32.TryParse(fields["a2_cfg"], out parsed)) { a2ConfigId = parsed; lastA2StatusAt = DateTime.Now; }
                if (fields.ContainsKey("a2_crc") && UInt32.TryParse(fields["a2_crc"].Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed)) { a2Crc = parsed; lastA2StatusAt = DateTime.Now; }
            }
            if (gridAiForm != null) gridAiForm.Receive(line);
            if (inkAiForm != null) inkAiForm.Receive(line);
            if (a2AiForm != null) a2AiForm.Receive(line);
        }

        private void UpdateCapabilities(string line)
        {
            UpdateGestureCapabilities(line);
            Dictionary<string, string> fields = GridAiForm.ParseFields(line); string protocol;
            protocol3 = fields.TryGetValue("protocol", out protocol) && protocol == "3";
            gridMapCapable = protocol3 && Capability(fields, line, "grid_map", "@G") && ByteCapability(fields, "map_bytes", 160);
            inkToneCapable = protocol3 && Capability(fields, line, "ink_tone", "@I") && ByteCapability(fields, "tone_bytes", 256);
            a2ModelCapable = protocol3 && ModelCommandCapability(fields, line, "2:a2");
            a2Capable = protocol3 && Capability(fields, line, "a2_params") && ByteCapability(fields, "a2_bytes", 196);
            SetPreviewCapabilities(line);
        }

        private static bool Capability(Dictionary<string, string> fields, string line, params string[] names)
        {
            foreach (string name in names)
            {
                string value;
                if (fields.TryGetValue(name, out value) && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase))) return true;
                if (name.StartsWith("@", StringComparison.Ordinal) && line.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (name.Contains("=") && line.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static bool ByteCapability(Dictionary<string, string> fields, string key, int expected)
        {
            string value; int parsed;
            return !fields.TryGetValue(key, out value) || !Int32.TryParse(value, out parsed) ? false : parsed == expected;
        }

        private static bool ModelCommandCapability(Dictionary<string, string> fields, string line, string command)
        {
            string commands;
            if (fields.TryGetValue("commands", out commands) && commands.IndexOf(command, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return line.IndexOf("models=0,1,2", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("models=0|1|2", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ResetGridConnection()
        {
            Array.Clear(gestureModelCapable, 0, gestureModelCapable.Length);
            ResetPreviewConnection();
            protocol3 = false; gridMapCapable = false; inkToneCapable = false; a2ModelCapable = false; a2Capable = false;
            lastInkStatusAt = DateTime.MinValue; lastA2StatusAt = DateTime.MinValue;
            inkConfigId = inkToneCrc = a2ConfigId = a2Crc = 0; gridConfigId = gridMapCrc = 0;
            if (gridAiForm != null) gridAiForm.Disconnected();
            if (inkAiForm != null) inkAiForm.Disconnected();
            if (a2AiForm != null) a2AiForm.Disconnected();
        }
    }
}
