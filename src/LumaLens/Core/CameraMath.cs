using System;

namespace LumaLens.Core
{
    internal static class CameraMath
    {
        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static float Setting(float value, float fallback, float min, float max) =>
            Finite(value) ? (float)Clamp(value, min, max) : fallback;

        internal static double Clamp(double value, double min, double max) =>
            Math.Max(min, Math.Min(max, value));

        internal static float ScaleDistance(float vanilla, float multiplier)
        {
            if (!Finite(vanilla) || vanilla <= 0f || !Finite(multiplier) || multiplier <= 0f)
                return vanilla;

            var scaled = vanilla * multiplier;
            return Finite(scaled) && scaled > 0f ? scaled : vanilla;
        }

        internal static float RelativeAngle(float degrees, float baseAngle, float vanillaLimit)
        {
            var relative = degrees - baseAngle;
            return Finite(relative) ? relative : vanillaLimit;
        }
    }

    internal readonly struct ZoomSettings
    {
        internal const float HardMinimum = 0.1f;
        internal const float HardMaximum = 3f;

        internal ZoomSettings(float min, float max, float initial, float speed, float tap, float delay, float smoothing)
        {
            min = CameraMath.Setting(min, 0.35f, HardMinimum, HardMaximum);
            max = CameraMath.Setting(max, 1.5f, HardMinimum, HardMaximum);
            Min = Math.Min(min, max);
            Max = Math.Max(min, max);
            Initial = Bound(CameraMath.Setting(initial, 1f, HardMinimum, HardMaximum));
            Speed = CameraMath.Setting(speed, 0.75f, 0.05f, 4f);
            Tap = CameraMath.Setting(tap, 0.06f, 0.005f, 0.5f);
            Delay = CameraMath.Setting(delay, 0.16f, 0f, 0.75f);
            Smoothing = CameraMath.Setting(smoothing, 0.11f, 0f, 1f);
        }

        internal float Min { get; }
        internal float Max { get; }
        internal float Initial { get; }
        internal float Speed { get; }
        internal float Tap { get; }
        internal float Delay { get; }
        internal float Smoothing { get; }

        internal float Bound(float value) => (float)CameraMath.Clamp(value, Min, Max);

        internal float SessionStart(bool remember, float? saved) =>
            remember && saved.HasValue && CameraMath.Finite(saved.Value) && saved.Value > 0
                ? Bound(saved.Value)
                : Initial;
    }

    internal readonly struct PitchSettings
    {
        internal PitchSettings(float low, float high, float correction)
        {
            low = CameraMath.Setting(low, 5f, 0f, 85f);
            high = CameraMath.Setting(high, 82f, 0f, 85f);
            Low = Math.Min(low, high);
            High = Math.Max(low, high);
            Correction = CameraMath.Setting(correction, 1f, 0f, 1f);
        }

        internal float Low { get; }
        internal float High { get; }
        internal float Correction { get; }

        internal float Limit(float baseAngle, float vanillaLimit, bool lower) =>
            CameraMath.RelativeAngle(lower ? Low : High, baseAngle, vanillaLimit);

        internal float WithTerrain(float manual, float traced)
        {
            var native = Math.Max(manual, traced);
            if (Correction == 1f || !CameraMath.Finite(manual) || !CameraMath.Finite(native))
                return native;

            return manual + (native - manual) * Correction;
        }
    }
}
