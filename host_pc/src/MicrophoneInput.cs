using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace MosaicConsole
{
    internal sealed class MicrophoneDevice
    {
        internal uint Id;
        internal string Name;
        public override string ToString() { return Name; }
    }

    // PCM stream from an explicitly selected Windows recording device. The
    // global Windows default is never changed; recognition and the meter use
    // the same samples. No recording is persisted by this class.
    internal sealed class MicrophoneInput : Stream
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Caps
        {
            public ushort Mid, Pid;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public uint Formats;
            public ushort Channels, Reserved;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct Format
        {
            public ushort Tag, Channels;
            public uint Rate, BytesPerSecond;
            public ushort Align, Bits, Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public IntPtr Data;
            public uint Length, Recorded;
            public UIntPtr User;
            public uint Flags, Loops;
            public IntPtr Next;
            public UIntPtr Reserved;
        }
        private delegate void Callback(IntPtr input, uint message, UIntPtr user, IntPtr p1, UIntPtr p2);
        [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveInGetDevCapsW(UIntPtr device, out Caps caps, uint bytes);
        [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr input, uint device, ref Format format, Callback callback, UIntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr input, IntPtr header, uint bytes);
        [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr input, IntPtr header, uint bytes);
        [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr input, IntPtr header, uint bytes);
        [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr input);
        [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr input);

        private readonly object gate = new object();
        private readonly Queue<byte[]> chunks = new Queue<byte[]>();
        private readonly List<IntPtr> headers = new List<IntPtr>(), buffers = new List<IntPtr>();
        private readonly Callback callback;
        private IntPtr handle;
        private byte[] current;
        private int offset, level, peak;
        private long position;
        private bool closed;
        private readonly bool retainSamples;
        internal const int SampleRate = 16000;
        private static readonly uint HeaderSize = (uint)Marshal.SizeOf(typeof(Header));
        internal int Level { get { return Interlocked.CompareExchange(ref level, 0, 0); } }
        internal int Peak { get { return Interlocked.CompareExchange(ref peak, 0, 0); } }

        internal static List<MicrophoneDevice> Devices()
        {
            List<MicrophoneDevice> devices = new List<MicrophoneDevice>();
            for (uint i = 0; i < waveInGetNumDevs(); i++)
            {
                Caps caps;
                if (waveInGetDevCapsW(new UIntPtr(i), out caps, (uint)Marshal.SizeOf(typeof(Caps))) == 0)
                    devices.Add(new MicrophoneDevice { Id = i, Name = caps.Name });
            }
            return devices;
        }

        internal MicrophoneInput(uint device, bool keepSamples = true)
        {
            retainSamples = keepSamples;
            callback = Receive;
            Format format = new Format { Tag = 1, Channels = 1, Rate = SampleRate, BytesPerSecond = SampleRate * 2, Align = 2, Bits = 16 };
            Check(waveInOpen(out handle, device, ref format, callback, UIntPtr.Zero, 0x30000), "打开麦克风");
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    IntPtr data = Marshal.AllocHGlobal(3200), header = Marshal.AllocHGlobal((int)HeaderSize);
                    buffers.Add(data); headers.Add(header);
                    Marshal.StructureToPtr(new Header { Data = data, Length = 3200 }, header, false);
                    Check(waveInPrepareHeader(handle, header, HeaderSize), "准备录音缓冲");
                    Check(waveInAddBuffer(handle, header, HeaderSize), "添加录音缓冲");
                }
                Check(waveInStart(handle), "启动麦克风");
            }
            catch { Dispose(); throw; }
        }

        private static void Check(uint code, string action)
        {
            if (code != 0) throw new IOException(action + "失败（Windows 音频错误 " + code + "）。请检查设备连接、麦克风权限或其他录音程序。");
        }

        private void Receive(IntPtr input, uint message, UIntPtr user, IntPtr p1, UIntPtr p2)
        {
            if (message != 0x3c0) return;
            lock (gate)
            {
                if (closed) return;
                Header h = (Header)Marshal.PtrToStructure(p1, typeof(Header));
                if (h.Recorded != 0)
                {
                    byte[] bytes = new byte[h.Recorded];
                    Marshal.Copy(h.Data, bytes, 0, bytes.Length);
                    int max = 0;
                    for (int i = 0; i + 1 < bytes.Length; i += 2)
                        max = Math.Max(max, Math.Abs((int)(short)(bytes[i] | (bytes[i + 1] << 8))));
                    int value = Math.Min(100, max * 100 / 32768);
                    Interlocked.Exchange(ref level, value);
                    if (value > peak) Interlocked.Exchange(ref peak, value);
                    // A stalled decoder must not grow an unbounded live queue.
                    if (retainSamples) {
                        if (chunks.Count < 100) chunks.Enqueue(bytes);
                        else { closed = true; Monitor.PulseAll(gate); return; }
                    }
                    Monitor.PulseAll(gate);
                }
                if (!closed) waveInAddBuffer(input, p1, HeaderSize);
            }
        }

        public override int Read(byte[] buffer, int start, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (start < 0 || count < 0 || start > buffer.Length - count) throw new ArgumentOutOfRangeException();
            if (count == 0) return 0;
            lock (gate)
            {
                while (!closed && current == null && chunks.Count == 0)
                    if (!Monitor.Wait(gate, 4000) && !closed && chunks.Count == 0)
                        throw new IOException("麦克风已停止提供声音，请检查蓝牙连接或重新选择输入设备。");
                if (closed) return 0;
                if (current == null) { current = chunks.Dequeue(); offset = 0; }
                int n = Math.Min(count, current.Length - offset);
                Buffer.BlockCopy(current, offset, buffer, start, n); offset += n;
                position += n;
                if (offset == current.Length) current = null;
                return n;
            }
        }

        protected override void Dispose(bool disposing)
        {
            IntPtr input;
            lock (gate) { closed = true; input = handle; handle = IntPtr.Zero; chunks.Clear(); current = null; Monitor.PulseAll(gate); }
            if (input != IntPtr.Zero)
            {
                waveInStop(input); waveInReset(input);
                foreach (IntPtr header in headers) waveInUnprepareHeader(input, header, HeaderSize);
                waveInClose(input);
                foreach (IntPtr header in headers) Marshal.FreeHGlobal(header);
                foreach (IntPtr data in buffers) Marshal.FreeHGlobal(data);
                headers.Clear(); buffers.Clear();
            }
            base.Dispose(disposing);
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        // SAPI's managed IStream adapter queries Length/Position even for a
        // live source. Advertise an open-ended read range; Dispose ends it.
        public override long Length { get { return Int64.MaxValue; } }
        public override long Position { get { lock (gate) return position; } set { Seek(value, SeekOrigin.Begin); } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            lock (gate) {
                if ((origin == SeekOrigin.Current && offset == 0) || (origin == SeekOrigin.Begin && offset == position)) return position;
                throw new NotSupportedException("实时麦克风不能倒带。");
            }
        }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
