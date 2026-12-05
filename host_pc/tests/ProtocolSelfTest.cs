using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MosaicConsole
{
    internal static class ProtocolSelfTest
    {
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void Main()
        {
            byte[] standard = System.Text.Encoding.ASCII.GetBytes("123456789");
            Require(HostProtocol.Crc16(standard, 0, standard.Length) == 0x29B1, "CRC16-CCITT vector failed");

            byte[] infoRequest = HostProtocol.Encode(HostProtocol.GetInfo, 0, null);
            byte[] expectedInfoRequest = new byte[] { 0xA5, 0x5A, 0x01, 0x02, 0x00, 0x00, 0x14, 0x9C };
            Require(infoRequest.SequenceEqual(expectedInfoRequest), "UART GET_INFO request bytes mismatch");

            byte[] command = HostProtocol.Encode(HostProtocol.SetView, 0x2A, new byte[] { 1 });
            FrameParser parser = new FrameParser();
            byte[] head = new byte[4];
            byte[] tail = new byte[command.Length - 4];
            Buffer.BlockCopy(command, 0, head, 0, head.Length);
            Buffer.BlockCopy(command, head.Length, tail, 0, tail.Length);
            IList<ProtocolFrame> first = parser.Feed(head);
            Require(first.Count == 0, "Parser emitted an incomplete frame");
            IList<ProtocolFrame> second = parser.Feed(tail);
            Require(second.Count == 1, "Parser did not emit one complete frame");
            Require(second[0].Type == HostProtocol.SetView && second[0].Sequence == 0x2A, "Frame header mismatch");
            Require(second[0].Payload.Length == 1 && second[0].Payload[0] == 1, "Frame payload mismatch");

            byte[] statusPayload = new byte[56];
            statusPayload[48] = 30;
            statusPayload[49] = 17;
            statusPayload[50] = 16;
            statusPayload[51] = 60;
            statusPayload[52] = 1;
            DeviceStatus status = DeviceStatus.Parse(statusPayload);
            Require(status != null && status.CaptureFps == 30 && status.PublishFps == 16, "Status decode mismatch");
            Require(status.HdmiFps == 60 && status.ViewMode == 1, "Status mode mismatch");
            string metricLine = "METRIC v=1 cap=100 proc=90 pub=89 hdmi=240 fps=0x3c181918 secs=4 sel=0 bad=0 noslot=5 state=0x00000000 cam=120 disp=110 cycles=4000000 view=0";
            TriModelMetrics metrics = TriModelMetrics.Parse(metricLine);
            Require(metrics != null && metrics.Status.CaptureFps == 24 && metrics.Status.ProcessFps == 25
                && metrics.Status.PublishFps == 24 && metrics.Status.HdmiFps == 60, "ASCII FPS byte order mismatch");
            Require(metrics.Status.HdmiFrames == 240 && metrics.Status.NoSlot == 5 && metrics.Seconds == 4, "ASCII counters mismatch");
            Require(TriModelMetrics.Parse(metricLine.Replace("pub=89 ", "")) == null, "Missing telemetry accepted");
            Require(TriModelMetrics.Parse(metricLine.Replace("cap=100", "cap=-1")) == null, "Negative counter accepted");
            Require(TriModelMetrics.Parse(metricLine.Replace("cap=100", "cap=4294967296")) == null, "Overflow counter accepted");
            Require(TriModelMetrics.Parse(metricLine + " cap=1") == null, "Duplicate telemetry accepted");
            Require(TriModelMetrics.Parse(metricLine.Replace("v=1", "v=2")) == null, "Unknown telemetry version accepted");
            Require(TriModelMetrics.Parse(metricLine.Replace("view=0", "view=2")) == null, "Unknown view accepted");

            TriModelLineBuffer lines = new TriModelLineBuffer();
            byte[] statusLine = Encoding.ASCII.GetBytes("STATUS phase=0 state=1 model=2 epoch=7 pending=none source=9 frames=12 error=0x00000000 tx_dropped=0\r\n");
            byte[] firstPart = new byte[19];
            byte[] secondPart = new byte[statusLine.Length - firstPart.Length];
            Buffer.BlockCopy(statusLine, 0, firstPart, 0, firstPart.Length);
            Buffer.BlockCopy(statusLine, firstPart.Length, secondPart, 0, secondPart.Length);
            Require(lines.Feed(firstPart).Count == 0, "ASCII line parser emitted a partial line");
            IList<string> completeLines = lines.Feed(secondPart);
            Require(completeLines.Count == 1, "ASCII line parser did not join a split STATUS line");
            TriModelLineEvent parsedStatus = TriModelLineParser.Parse(completeLines[0]);
            Require(parsedStatus.Kind == TriModelLineKind.Status && parsedStatus.Status.Model == 2, "Tri-model status parse failed");
            Require(parsedStatus.Status.Epoch == 7 && parsedStatus.Status.Frames == 12 && parsedStatus.Status.Pending == -1, "Tri-model status fields mismatch");
            Require(TriModelLineParser.Parse("STATUS model=2").Kind == TriModelLineKind.Error, "Malformed STATUS line was accepted");
            Require(TriModelLineParser.Parse("KEY ACK model=1").Kind == TriModelLineKind.KeyAck, "Physical-key acknowledgement was not recognized");
            Require(TriModelLineParser.Parse("ERR busy").Kind == TriModelLineKind.Busy, "Busy response was not recognized");
            Require(TriModelLineParser.Parse("FAULT error=0x00000001").Kind == TriModelLineKind.Fault, "Fault response was not recognized");
            Require(TriModelLineParser.Parse("A2_ACK id=305419896 epoch=7 crc=12345678").Kind == TriModelLineKind.A2Ack, "A2 ACK response was not recognized");
            Require(TriModelLineParser.Parse("A2_APPLIED id=305419896 epoch=8 crc=12345678").Kind == TriModelLineKind.A2Applied, "A2 APPLIED response was not recognized");
            Require(TriModelLineParser.Parse("A2_FRAME_PUBLISHED id=305419896 epoch=8 source=9 crc=12345678").Kind == TriModelLineKind.A2FramePublished, "A2 frame response was not recognized");

            A2ParameterPlan a2 = A2ParameterPlan.Parse("{\"model\":\"a2\",\"tint\":[-1,2,3],\"brightness\":16,\"contrast_q8\":256,\"outline_strength\":2,\"reason\":\"变亮一点\"}");
            Require(a2.Parameters.Length == 196 && a2.Parameters[0] >= 0 && a2.Parameters[191] >= 0, "A2 palette compilation failed");
            Require(a2.Near == 1935 && a2.Strong == 5635 && a2.Parameters[192] == 0x8F && a2.Parameters[193] == 0x07, "A2 threshold compilation failed");
            byte[] a2Packet = a2.Packet(0x12345678, 7);
            string a2PacketText = Encoding.ASCII.GetString(a2Packet);
            Require(a2PacketText.StartsWith("@A 7856341207000000", StringComparison.Ordinal), "A2 packet header/byte order failed");
            Require(a2PacketText.EndsWith("\n", StringComparison.Ordinal) && a2PacketText.Length == 421, "A2 packet framing failed");
            Require(A2ParameterPlan.Default().ContrastQ8 == 256 && A2ParameterPlan.Default().OutlineStrength == 2 && A2ParameterPlan.Default().Parameters.Length == 196, "A2 defaults failed");
            bool rejected = false; try { A2ParameterPlan.Parse("{\"model\":\"a2\",\"tint\":[0,0,0],\"brightness\":33,\"contrast_q8\":256,\"outline_strength\":2,\"reason\":\"bad\"}"); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "A2 out-of-range brightness accepted");

            Require(TriAgentInterpreter.Interpret("切换到水墨", -1).Model == 0, "Ink intent mismatch");
            Require(TriAgentInterpreter.Interpret("启用 Grid80", -1).Model == 1, "Grid80 intent mismatch");
            Require(TriAgentInterpreter.Interpret("切换成漫画", -1).Model == 2, "A2 intent mismatch");
            Require(TriAgentInterpreter.Interpret("查询当前状态", -1).Kind == TriAgentIntentKind.QueryStatus, "Status intent mismatch");
            Require(TriAgentInterpreter.Interpret("板子支持什么能力", -1).Kind == TriAgentIntentKind.QueryCapabilities, "Capability intent mismatch");
            Require(TriAgentInterpreter.Interpret("把水墨调得更浓", -1).Kind == TriAgentIntentKind.Unknown, "Unsupported parameter intent was accepted");
            Require(TriAgentInterpreter.Interpret("恢复上一配置", -1).Kind == TriAgentIntentKind.Unknown, "Undo without history was accepted");
            TriAgentIntent undo = TriAgentInterpreter.Interpret("撤销上一配置", 1);
            Require(undo.Kind == TriAgentIntentKind.Undo && undo.Model == 1, "Undo with valid history failed");
            Require(TriAgentInterpreter.Interpret("", -1).Kind == TriAgentIntentKind.Unknown, "Empty input was accepted");

            Console.WriteLine("PROTOCOL_SELF_TEST_PASS");
        }
    }
}
