using System;
using System.Collections.Generic;

namespace MosaicConsole
{
    // CameraSource is a source-frame sequence, whereas CaptureFps counts only
    // complete frames admitted to DDR. Estimate input rate from real samples.
    internal sealed class CameraSourceRate
    {
        private sealed class Sample { public double Time; public ulong Frames; }
        private readonly List<Sample> samples = new List<Sample>();
        private uint lastSource;
        private ulong frames;
        private double lastTime;
        internal double? Value { get; private set; }

        internal void Reset() { samples.Clear(); frames = 0; Value = null; }

        internal double? Observe(uint source, double now)
        {
            if (Double.IsNaN(now) || Double.IsInfinity(now)) return Value;
            if (samples.Count != 0)
            {
                bool wrapped = lastSource >= 0xf0000000u && source <= 0x0fffffffu;
                if (now < lastTime || now - lastTime > 2.5 || (source < lastSource && !wrapped)) Reset();
                else if (now == lastTime) return Value;
            }
            if (samples.Count != 0) frames += unchecked(source - lastSource);
            lastSource = source; lastTime = now;
            samples.Add(new Sample { Time = now, Frames = frames });
            while (samples.Count > 2 && now - samples[1].Time >= 5) samples.RemoveAt(0);
            Sample first = samples[0];
            if (now - first.Time >= 2) Value = (frames - first.Frames) / (now - first.Time);
            return Value;
        }
    }
}
