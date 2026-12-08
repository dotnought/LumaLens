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

        // Update builds the offset as (0, cos(pitch), sin(pitch)) and looks
        // back toward the focus. Zero is overhead; crossing it reverses heading.
        // Use the level's rest pose to select the native branch.
        internal static bool UsesNegativeOrbit(float baseAngle) => baseAngle <= 0f;

        internal static float ViewingAngle(float baseAngle, float manualPitch)
        {
            var combined = baseAngle + manualPitch;
            return 90f + (UsesNegativeOrbit(baseAngle) ? combined : -combined);
        }

        internal static float GuardOrbitPitch(float baseAngle, float relative)
        {
            if (!Finite(baseAngle) || !Finite(relative))
                return relative;
            var negative = UsesNegativeOrbit(baseAngle);
            var combined = Clamp(baseAngle + relative, negative ? -90f : 1f, negative ? -1f : 90f);
            return (float)combined - baseAngle;
        }

        internal static float GameplayPitch(float native, float baseAngle, float manual, bool gameplay) =>
            gameplay && Finite(baseAngle) && Finite(manual) ? GuardOrbitPitch(baseAngle, manual) : native;

        internal static float RecoverDistance(float desired, float clearance, float previous,
            float seconds, float recoveryDuration)
        {
            var safe = Math.Min(desired, clearance);
            if (!Finite(previous) || safe <= previous || recoveryDuration <= 0f)
                return safe;

            var blended = safe + (previous - safe) * (float)Math.Exp(-3d * Math.Max(0f, seconds) / recoveryDuration);
            return safe - blended < 0.01f ? safe : blended;
        }

        internal static float FeelerDistance(float desired, float predictedDesired, OrbitClearanceResult predicted, float weight)
        {
            // Require a certified clear interval ending at a measured contact.
            // Origin overlap or an inconclusive forecast cannot pull the camera in.
            if ((predicted.Limit != OrbitLimit.SweptContact && predicted.Limit != OrbitLimit.Visibility) ||
                !Finite(predicted.ClearStart) ||
                predicted.Distance <= predicted.ClearStart || predictedDesired <= 0f)
                return desired;
            return desired * (1f - weight * (1f - predicted.Distance / predictedDesired));
        }

        internal static float PredictiveDistance(float hard, float clearStart, float soft, float previous,
            float seconds, float inwardDuration, float outwardDuration)
        {
            var floor = Finite(clearStart) ? Math.Min(clearStart, hard) : 0f;
            var target = (float)Clamp(soft, floor, hard);
            if (!Finite(previous))
                return target;

            var next = target < previous && inwardDuration > 0f
                ? target + (previous - target) * (float)Math.Exp(-3d * Math.Max(0f, seconds) / inwardDuration)
                : RecoverDistance(target, target, previous, seconds, outwardDuration);
            return (float)Clamp(next, floor, hard);
        }

        internal static float RelativeAngle(float viewingAngle, float baseAngle, float vanillaLimit)
        {
            var combined = UsesNegativeOrbit(baseAngle) ? viewingAngle - 90f : 90f - viewingAngle;
            var relative = combined - baseAngle;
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
        internal PitchSettings(float low, float high)
        {
            low = CameraMath.Setting(low, 5f, 0f, 85f);
            high = CameraMath.Setting(high, 82f, 0f, 85f);
            Low = Math.Min(low, high);
            High = Math.Max(low, high);
        }

        internal float Low { get; }
        internal float High { get; }

        internal float Limit(float baseAngle, float vanillaLimit, bool lower) =>
            CameraMath.RelativeAngle(lower == CameraMath.UsesNegativeOrbit(baseAngle) ? Low : High, baseAngle, vanillaLimit);
    }
}
