using System;

namespace MosaicConsole
{
    internal enum GesturePose
    {
        None,
        Unknown,
        One,
        Two,
        Three,
        OpenPalm,
        Fist
    }

    internal static class GesturePoseNames
    {
        internal static GesturePose Parse(string value)
        {
            if (String.Equals(value, "one", StringComparison.OrdinalIgnoreCase)) return GesturePose.One;
            if (String.Equals(value, "two", StringComparison.OrdinalIgnoreCase)) return GesturePose.Two;
            if (String.Equals(value, "three", StringComparison.OrdinalIgnoreCase)) return GesturePose.Three;
            if (String.Equals(value, "open_palm", StringComparison.OrdinalIgnoreCase)) return GesturePose.OpenPalm;
            if (String.Equals(value, "fist", StringComparison.OrdinalIgnoreCase)) return GesturePose.Fist;
            return String.Equals(value, "none", StringComparison.OrdinalIgnoreCase) ? GesturePose.None : GesturePose.Unknown;
        }

        internal static string Display(GesturePose pose)
        {
            switch (pose)
            {
                case GesturePose.One: return "一指";
                case GesturePose.Two: return "二指";
                case GesturePose.Three: return "三指";
                case GesturePose.OpenPalm: return "张掌";
                case GesturePose.Fist: return "握拳";
                case GesturePose.Unknown: return "手势不确定 / 多只手";
                default: return "未检测到手势";
            }
        }
    }

    internal static class GestureCommandMap
    {
        internal static int? ModelFor(GesturePose pose)
        {
            if (pose == GesturePose.One) return 1;
            if (pose == GesturePose.Two) return 0;
            if (pose == GesturePose.Three) return 2;
            return null;
        }

        internal static int? ViewFor(GesturePose pose)
        {
            if (pose == GesturePose.OpenPalm) return 1;
            if (pose == GesturePose.Fist) return 0;
            return null;
        }
    }

    internal sealed class GestureDebouncer
    {
        private readonly int requiredSamples;
        private readonly long holdMilliseconds;
        private readonly long releaseMilliseconds;
        private readonly long cooldownMilliseconds;
        private GesturePose candidate;
        private long candidateSince = -1;
        private int candidateSamples;
        private GesturePose latched;
        private long neutralSince = -1;
        private long lastTrigger = -1;
        private long lastSample = -1;
        private bool mustRelease;

        internal GestureDebouncer()
            : this(8, 600, 350, 1400)
        {
        }

        internal GestureDebouncer(int requiredSamples, long holdMilliseconds, long releaseMilliseconds, long cooldownMilliseconds)
        {
            this.requiredSamples = Math.Max(1, requiredSamples);
            this.holdMilliseconds = Math.Max(0, holdMilliseconds);
            this.releaseMilliseconds = Math.Max(0, releaseMilliseconds);
            this.cooldownMilliseconds = Math.Max(0, cooldownMilliseconds);
            Reset();
        }

        internal GesturePose Observe(GesturePose pose, long timestampMilliseconds, bool armed)
        {
            if (!armed)
            {
                RequireRelease();
                return GesturePose.None;
            }

            if (lastSample >= 0 && (timestampMilliseconds <= lastSample || timestampMilliseconds - lastSample > 350))
            { candidateSince = -1; candidate = GesturePose.None; candidateSamples = 0; neutralSince = -1; }
            if (timestampMilliseconds <= lastSample) return GesturePose.None;
            lastSample = timestampMilliseconds;

            if (mustRelease)
            {
                if (pose != GesturePose.None) { neutralSince = -1; return GesturePose.None; }
                if (neutralSince < 0) neutralSince = timestampMilliseconds;
                if (timestampMilliseconds - neutralSince >= releaseMilliseconds)
                { mustRelease = false; latched = GesturePose.None; neutralSince = -1; }
                return GesturePose.None;
            }

            if (pose == GesturePose.None)
            {
                candidate = GesturePose.None;
                candidateSince = -1;
                candidateSamples = 0;
                if (latched != GesturePose.None)
                {
                    if (neutralSince < 0) neutralSince = timestampMilliseconds;
                    if (timestampMilliseconds - neutralSince >= releaseMilliseconds)
                    {
                        latched = GesturePose.None;
                        neutralSince = -1;
                    }
                }
                return GesturePose.None;
            }

            neutralSince = -1;
            if (latched != GesturePose.None) return GesturePose.None;
            if (!IsActionable(pose))
            {
                candidate = GesturePose.None;
                candidateSince = -1;
                candidateSamples = 0;
                return GesturePose.None;
            }

            if (candidate != pose)
            {
                candidate = pose;
                candidateSince = timestampMilliseconds;
                candidateSamples = 1;
                return GesturePose.None;
            }

            candidateSamples++;
            if (candidateSamples < requiredSamples || timestampMilliseconds - candidateSince < holdMilliseconds)
                return GesturePose.None;
            if (lastTrigger >= 0 && timestampMilliseconds - lastTrigger < cooldownMilliseconds)
                return GesturePose.None;

            latched = pose;
            lastTrigger = timestampMilliseconds;
            return pose;
        }

        internal void Reset()
        {
            candidate = GesturePose.None;
            candidateSince = -1;
            candidateSamples = 0;
            latched = GesturePose.None;
            neutralSince = -1;
            lastTrigger = -1;
            lastSample = -1; mustRelease = false;
        }

        internal void RequireRelease()
        {
            candidate = GesturePose.None; candidateSince = -1; candidateSamples = 0;
            neutralSince = -1; mustRelease = true;
        }

        private static bool IsActionable(GesturePose pose)
        {
            return pose == GesturePose.One || pose == GesturePose.Two || pose == GesturePose.Three
                || pose == GesturePose.OpenPalm || pose == GesturePose.Fist;
        }
    }
}
