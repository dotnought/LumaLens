using System;

namespace LumaLens.Core
{
    internal readonly struct FramingSettings
    {
        internal const float DefaultHeight = 0.9f;
        internal const float DefaultFullAngle = 15f;
        internal const float DefaultNativeAngle = 45f;
        internal const float HeightLimit = 3f;

        internal FramingSettings(bool enabled, float maximumHeight, float fullAngle, float nativeAngle)
        {
            Enabled = enabled;
            MaximumHeight = CameraMath.Setting(maximumHeight, DefaultHeight, 0f, HeightLimit);
            fullAngle = CameraMath.Setting(fullAngle, DefaultFullAngle, 0f, 90f);
            nativeAngle = CameraMath.Setting(nativeAngle, DefaultNativeAngle, 0f, 90f);
            FullAngle = fullAngle < nativeAngle ? fullAngle : DefaultFullAngle;
            NativeAngle = fullAngle < nativeAngle ? nativeAngle : DefaultNativeAngle;
        }

        internal bool Enabled { get; }
        internal float MaximumHeight { get; }
        internal float FullAngle { get; }
        internal float NativeAngle { get; }

        internal float Elevation(float effectiveAngle, float? torsoHeight)
        {
            if (!Enabled || MaximumHeight == 0f || !CameraMath.Finite(effectiveAngle) || effectiveAngle >= NativeAngle)
                return 0f;

            var height = torsoHeight.HasValue
                ? CameraMath.Setting(torsoHeight.Value, MaximumHeight, 0f, MaximumHeight)
                : MaximumHeight;
            var fraction = Math.Min(1f, (NativeAngle - effectiveAngle) / (NativeAngle - FullAngle));
            return height * fraction * fraction * (3f - 2f * fraction);
        }

        internal static float EffectiveAngle(float baseAngle, float manual, float traced, float correction)
        {
            if (!CameraMath.Finite(baseAngle) || !CameraMath.Finite(manual) || !CameraMath.Finite(traced))
                return float.NaN;

            var raised = Math.Max(manual, traced);
            return baseAngle + (correction == 1f ? raised : manual + (raised - manual) * correction);
        }

        internal static float? TorsoRise(float bodyBottom, float bodyHeight, float pivotY)
        {
            if (!CameraMath.Finite(bodyBottom) || !CameraMath.Finite(bodyHeight) || !CameraMath.Finite(pivotY) ||
                bodyHeight < 0.4f || bodyHeight > 5f)
                return null;

            // Use the upper half of the collision body as a scale estimate rather than an animated bone.
            var rise = bodyBottom + bodyHeight * 0.6f - pivotY;
            return CameraMath.Finite(rise) ? Math.Max(0f, rise) : (float?)null;
        }

        internal static float SmoothElevation(float previous, float target, float seconds)
        {
            // Lower the input to the native smoother as soon as the angle or configured cap requires it.
            if (target <= previous)
                return target;
            if (!CameraMath.Finite(seconds) || seconds <= 0f)
                return previous;

            var next = target + (previous - target) * (float)Math.Exp(-seconds / 0.1f);
            return Math.Abs(next - target) < 0.0001f ? target : next;
        }
    }
}
