using System;
using System.Collections.Generic;

namespace MosaicConsole
{
    internal sealed class ProtocolFrame
    {
        public byte Type;
        public byte Sequence;
        public byte[] Payload;
    }

    internal sealed class DeviceStatus
    {
        public UInt32 UptimeMs;
        public UInt32 Captured;
        public UInt32 Processed;
        public UInt32 Published;
        public UInt32 HdmiFrames;
        public UInt32 Selected;
        public UInt32 Invalid;
        public UInt32 NoSlot;
        public UInt32 State;
        public UInt32 CameraSource;
        public UInt32 DisplaySource;
        public UInt32 LastJobCycles;
        public byte CaptureFps;
        public byte ProcessFps;
        public byte PublishFps;
        public byte HdmiFps;
        public byte ViewMode;

        public static DeviceStatus Parse(byte[] payload)
        {
            if (payload == null || payload.Length != 56) return null;
            DeviceStatus value = new DeviceStatus();
            value.UptimeMs = ReadUInt32(payload, 0);
            value.Captured = ReadUInt32(payload, 4);
            value.Processed = ReadUInt32(payload, 8);
            value.Published = ReadUInt32(payload, 12);
            value.HdmiFrames = ReadUInt32(payload, 16);
            value.Selected = ReadUInt32(payload, 20);
            value.Invalid = ReadUInt32(payload, 24);
            value.NoSlot = ReadUInt32(payload, 28);
            value.State = ReadUInt32(payload, 32);
            value.CameraSource = ReadUInt32(payload, 36);
            value.DisplaySource = ReadUInt32(payload, 40);
            value.LastJobCycles = ReadUInt32(payload, 44);
            value.CaptureFps = payload[48];
            value.ProcessFps = payload[49];
            value.PublishFps = payload[50];
            value.HdmiFps = payload[51];
            value.ViewMode = payload[52];
            return value;
        }

        private static UInt32 ReadUInt32(byte[] data, int offset)
        {
            return (UInt32)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
        }
    }

    internal sealed class DeviceInfo
    {
        public UInt32 FirmwareMagic;
        public byte ProtocolVersion;
        public byte FirmwareVersion;
        public UInt32 WeightsCrc;
        public UInt32 ParametersCrc;

        public static DeviceInfo Parse(byte[] payload)
        {
            if (payload == null || payload.Length != 16) return null;
            DeviceInfo value = new DeviceInfo();
            value.FirmwareMagic = BitConverter.ToUInt32(payload, 0);
            value.ProtocolVersion = payload[4];
            value.FirmwareVersion = payload[5];
            value.WeightsCrc = BitConverter.ToUInt32(payload, 8);
            value.ParametersCrc = BitConverter.ToUInt32(payload, 12);
            return value;
        }
    }

    internal static class HostProtocol
    {
        public const byte Version = 1;
        public const byte Ping = 0x01;
        public const byte GetInfo = 0x02;
        public const byte GetStatus = 0x03;
        public const byte SetView = 0x10;
        public const byte Ack = 0x80;
        public const byte Status = 0x81;
        public const byte Info = 0x82;
        public const byte Error = 0xFF;

        public static byte[] Encode(byte type, byte sequence, byte[] payload)
        {
            if (payload == null) payload = new byte[0];
            if (payload.Length > 64) throw new ArgumentOutOfRangeException("payload");
            byte[] frame = new byte[8 + payload.Length];
            frame[0] = 0xA5;
            frame[1] = 0x5A;
            frame[2] = Version;
            frame[3] = type;
            frame[4] = sequence;
            frame[5] = (byte)payload.Length;
            Buffer.BlockCopy(payload, 0, frame, 6, payload.Length);
            UInt16 crc = Crc16(frame, 2, 4 + payload.Length);
            frame[6 + payload.Length] = (byte)crc;
            frame[7 + payload.Length] = (byte)(crc >> 8);
            return frame;
        }

        public static UInt16 Crc16(byte[] data, int offset, int count)
        {
            UInt16 crc = 0xFFFF;
            for (int i = 0; i < count; i++)
            {
                crc ^= (UInt16)(data[offset + i] << 8);
                for (int bit = 0; bit < 8; bit++)
                    crc = (UInt16)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
            }
            return crc;
        }
    }

    internal sealed class FrameParser
    {
        private readonly List<byte> buffer = new List<byte>();

        public IList<ProtocolFrame> Feed(byte[] data)
        {
            List<ProtocolFrame> frames = new List<ProtocolFrame>();
            if (data != null) buffer.AddRange(data);
            while (true)
            {
                while (buffer.Count >= 2 && (buffer[0] != 0xA5 || buffer[1] != 0x5A)) buffer.RemoveAt(0);
                if (buffer.Count < 6) break;
                int length = buffer[5];
                if (buffer[2] != HostProtocol.Version || length > 64)
                {
                    buffer.RemoveAt(0);
                    continue;
                }
                int total = 8 + length;
                if (buffer.Count < total) break;
                byte[] candidate = buffer.GetRange(0, total).ToArray();
                UInt16 expected = (UInt16)(candidate[6 + length] | (candidate[7 + length] << 8));
                UInt16 actual = HostProtocol.Crc16(candidate, 2, 4 + length);
                buffer.RemoveRange(0, total);
                if (expected != actual) continue;
                byte[] payload = new byte[length];
                Buffer.BlockCopy(candidate, 6, payload, 0, length);
                frames.Add(new ProtocolFrame { Type = candidate[3], Sequence = candidate[4], Payload = payload });
            }
            return frames;
        }
    }
}
