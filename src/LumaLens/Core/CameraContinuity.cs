using System;

namespace LumaLens.Core
{
    internal enum ViewUse { Gameplay, Hold, Native }

    internal readonly struct CameraPerspective
    {
        internal CameraPerspective(float pitch, float yaw, float distance, float elevation)
        {
            Pitch = pitch;
            Yaw = yaw;
            Distance = distance;
            Elevation = elevation;
        }

        // The selected manual angle in physical degrees below horizontal on the native branch.
        internal float Pitch { get; }
        internal float Yaw { get; }
        internal float Distance { get; }
        internal float Elevation { get; }

        internal CameraPerspective WithZoom(float zoom) =>
            new CameraPerspective(Pitch, Yaw, CameraMath.ScaleDistance(Distance, zoom), Elevation);
    }

    internal sealed class CameraContinuity
    {
        internal const float DefaultDuration = 0.3f;
        internal const float MaximumDuration = 2f;
        private CameraPerspective? _saved;
        private CameraPerspective? _from;
        private float _started;
        private bool _scripted;
        private bool _restorePitch;
        internal ViewUse Use { get; private set; } = ViewUse.Native;
        internal CameraPerspective? Projected { get; private set; }
        internal bool HasSelection => _saved.HasValue;
#if LUMALENS_DEV
        internal CameraPerspective? Saved => _saved;
#endif
        internal bool Returning => _from.HasValue;
        internal bool Reapply { get; private set; }
        internal float RestoreDistance { get; private set; } = float.NaN;

        internal static ViewUse Decide(ContextKind context, bool scriptedMode, bool trackingMode, bool eligible,
            bool provenCamera, bool renderReady, bool differentPlayer, bool menuInput, bool recentOwner)
        {
            if (!renderReady || differentPlayer || scriptedMode || context == ContextKind.Scripted)
                return ViewUse.Native;
            if (eligible && context == ContextKind.Gameplay && !menuInput)
                return ViewUse.Gameplay;
            if (provenCamera && (menuInput || context == ContextKind.Overlay || context == ContextKind.OptionalActivity ||
                (context == ContextKind.Gameplay && (trackingMode || recentOwner)) ||
                (context == ContextKind.Unknown && recentOwner)))
                return ViewUse.Hold;
            return ViewUse.Native;
        }

        internal static bool SceneEndsIdentity(bool cameraAlive, bool playerAlive) => !cameraAlive || !playerAlive;

        internal void Observe(CameraPerspective native)
        {
            if (Use == ViewUse.Gameplay && !Projected.HasValue)
                _saved = native;
        }

        internal void ObserveGameplay(CameraPerspective native)
        {
            Use = ViewUse.Gameplay;
            Observe(native);
        }

        internal void Handoff(bool scripted)
        {
            Use = ViewUse.Native;
            _scripted |= scripted;
            _from = null;
            Projected = null;
            Reapply = false;
            RestoreDistance = float.NaN;
        }

        internal void Step(ViewUse use, CameraPerspective native, float zoom, float now, float duration,
            bool restoreScriptPitch, float yawPeriod)
        {
            var previous = Use;
            Use = use;
            if (Reapply && previous == use)
                return;
            Reapply = false;
            RestoreDistance = float.NaN;
            if (!(_saved is CameraPerspective saved))
            {
                Projected = null;
                return;
            }

            var gameplay = native.WithZoom(zoom);
            if (previous == ViewUse.Native)
            {
                _restorePitch = !_scripted || restoreScriptPitch;
                _scripted = false;
                _started = now;
                _from = new CameraPerspective(native.Pitch, native.Yaw, native.Distance, 0f);
            }
            else if (previous == ViewUse.Gameplay && use == ViewUse.Hold && !_from.HasValue)
                _restorePitch = true;
            else if (previous == ViewUse.Hold && use == ViewUse.Gameplay && !_from.HasValue)
            {
                // Only a native takeover supplies a different pose to blend from.
                var held = saved.WithZoom(zoom);
                Projected = new CameraPerspective(_restorePitch ? held.Pitch : native.Pitch,
                    held.Yaw, held.Distance, held.Elevation);
                RestoreDistance = saved.Distance;
                Reapply = true;
                return;
            }

            var framing = use == ViewUse.Hold ? saved.WithZoom(zoom) : gameplay;
            var destination = new CameraPerspective(_restorePitch ? saved.Pitch : native.Pitch, saved.Yaw,
                framing.Distance, framing.Elevation);
            if (_from is CameraPerspective from)
            {
                var weight = BlendWeight(now - _started, duration);
                if (weight < 1f)
                {
                    Projected = new CameraPerspective(Blend(from.Pitch, destination.Pitch, weight),
                        Blend(from.Yaw, destination.Yaw, weight, yawPeriod),
                        Blend(from.Distance, destination.Distance, weight), Blend(from.Elevation, destination.Elevation, weight));
                    return;
                }

                _from = null;
                Projected = destination;
                Reapply = use == ViewUse.Gameplay;
                return;
            }

            Projected = use == ViewUse.Hold ? destination : (CameraPerspective?)null;
        }

        internal void ResumeActivity(float zoom, ViewUse use = ViewUse.Gameplay, float currentDistance = float.NaN)
        {
            Use = use;
            _scripted = false;
            _restorePitch = true;
            _from = null;
            var canUseCurrent = CameraMath.Finite(currentDistance) && currentDistance > 0f;
            Projected = _saved is CameraPerspective saved
                ? new CameraPerspective(saved.Pitch, saved.Yaw, canUseCurrent ? currentDistance : saved.Distance, saved.Elevation).WithZoom(zoom)
                : (CameraPerspective?)null;

            // Restore the zoom multiplier without overwriting the activity's live
            // level baseline with a distance saved before the takeover.
            RestoreDistance = canUseCurrent ? float.NaN : _saved?.Distance ?? float.NaN;
            Reapply = use == ViewUse.Gameplay && Projected.HasValue;
        }

        internal void Complete(CameraPerspective native)
        {
            Reapply = false;
            Projected = null;
            RestoreDistance = float.NaN;
            Observe(native);
        }

        internal void Clear()
        {
            Handoff(false);
            _scripted = false;
            _saved = null;
        }

        internal static float BlendWeight(float elapsed, float duration)
        {
            var seconds = CameraMath.Setting(duration, DefaultDuration, 0f, MaximumDuration);
            var t = seconds == 0f ? 1f : (float)CameraMath.Clamp(elapsed / seconds, 0d, 1d);
            return t * t * (3f - 2f * t);
        }

        private static float Blend(float from, float to, float weight, float period = 0f)
        {
            if (!CameraMath.Finite(from) || !CameraMath.Finite(to))
                return to;
            var distance = to - from;
            if (period > 0f)
                distance -= (float)Math.Round(distance / period) * period;
            return from + distance * weight;
        }
    }
}
