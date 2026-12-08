using System;

namespace LumaLens.Core
{
    internal readonly struct FramingSettings
    {
        internal const float DefaultHeight = 0.9f;
        internal const float DefaultFullAngle = 15f;
        internal const float DefaultNativeAngle = 45f;
        internal const float HeightLimit = 3f;
        private const float MinimumTorsoRise = 0.05f;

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

        internal float Elevation(float renderedAngle, float? torsoRise)
        {
            if (!Enabled || MaximumHeight == 0f || !CameraMath.Finite(renderedAngle) || renderedAngle >= NativeAngle)
                return 0f;

            var height = HeightCap(torsoRise);
            var fraction = Math.Min(1f, (NativeAngle - renderedAngle) / (NativeAngle - FullAngle));
            return height * fraction * fraction * (3f - 2f * fraction);
        }

        internal float HeightCap(float? torsoRise) =>
            torsoRise is float rise && CameraMath.Finite(rise) && rise >= MinimumTorsoRise
                ? Math.Min(rise, MaximumHeight)
                : MaximumHeight;

        internal static float ViewingAngle(float forwardX, float forwardY, float forwardZ)
        {
            if (!CameraMath.Finite(forwardX) || !CameraMath.Finite(forwardY) || !CameraMath.Finite(forwardZ) ||
                (forwardX == 0f && forwardY == 0f && forwardZ == 0f))
                return float.NaN;

            // Unity is Y-up. atan2 is equivalent to asin(-y) for a unit forward vector.
            var horizontal = Math.Sqrt((double)forwardX * forwardX + (double)forwardZ * forwardZ);
            return (float)(Math.Atan2(-forwardY, horizontal) * (180d / Math.PI));
        }

        internal static float ReconstructedPitch(float baseAngle, float manual, float traced, float correction)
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
            // Keep the sign for diagnostics. A collider that gives a negligible or negative rise is an
            // unreliable cap on lift from this tracking origin.
            return CameraMath.Finite(rise) ? rise : (float?)null;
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
