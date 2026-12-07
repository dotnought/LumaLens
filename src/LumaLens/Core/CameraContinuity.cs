using System;

namespace LumaLens.Core
{
    internal enum CameraViewMode { Native, Gameplay, Interaction }

    [Flags]
    internal enum CameraViewEvent { None = 0, Held = 1, Handoff = 2, BlendStarted = 4, BlendEnded = 8 }

    internal readonly struct CameraPerspective
    {
        internal CameraPerspective(float pitch, float yaw, float distance, float elevation)
        {
            Pitch = pitch;
            Yaw = yaw;
            Distance = distance;
            Elevation = elevation;
        }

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
        private CameraPerspective? _selected;
        private CameraPerspective? _from;
        private float _started;
        private bool _restorePitch = true;
        private bool _restoreYaw = true;
        private bool _scriptedHandoff;

        internal CameraViewMode Mode { get; private set; }
        internal CameraPerspective? Projection { get; private set; }
        internal CameraPerspective? ReapplyOrbit { get; private set; }
        internal bool HasSelection => _selected.HasValue;
        internal bool IsRestoring => _from.HasValue && Mode == CameraViewMode.Gameplay;

        internal static CameraViewMode Classify(ContextKind context, bool eligible, bool namedScript,
            bool sameTrackingTarget, bool briefUnknownContext, bool uiOpen)
        {
            if (namedScript || context == ContextKind.Scripted)
                return CameraViewMode.Native;
            if (eligible)
                return context == ContextKind.Gameplay && !uiOpen ? CameraViewMode.Gameplay : CameraViewMode.Interaction;

            // A brief missing context or a presentation-only mode is tolerable while the same proven
            // local target is still tracked. Callers never use this to authorize camera input.
            var compatibleInteraction = context == ContextKind.Overlay || context == ContextKind.OptionalActivity ||
                (context == ContextKind.Gameplay && uiOpen);
            return sameTrackingTarget && (compatibleInteraction || briefUnknownContext)
                ? CameraViewMode.Interaction : CameraViewMode.Native;
        }

        internal void Capture(CameraPerspective native)
        {
            if (Mode == CameraViewMode.Gameplay && !_from.HasValue && !Projection.HasValue)
                _selected = native;
        }

        internal CameraViewEvent Handoff(bool scripted)
        {
            var change = Mode != CameraViewMode.Native ? CameraViewEvent.Handoff : CameraViewEvent.None;
            _scriptedHandoff |= scripted;
            Mode = CameraViewMode.Native;
            Projection = null;
            ReapplyOrbit = null;
            _from = null;
            return change;
        }

        internal CameraViewEvent Step(CameraViewMode next, CameraPerspective native, float zoom, float now,
            float duration, bool restoreScriptPitch, float yawPeriod)
        {
            if (next == CameraViewMode.Native)
                return Handoff(false);

            var previous = Mode;
            Mode = next;
            if (next == previous && ReapplyOrbit.HasValue)
                return CameraViewEvent.None;
            ReapplyOrbit = null;
            if (!(_selected is CameraPerspective selected))
            {
                Projection = null;
                return CameraViewEvent.None;
            }

            var events = CameraViewEvent.None;
            var nominal = native.WithZoom(zoom);
            if (next != previous)
            {
                if (previous == CameraViewMode.Native)
                {
                    _restorePitch = !_scriptedHandoff || restoreScriptPitch;
                    _restoreYaw = true;
                    _scriptedHandoff = false;
                    _from = new CameraPerspective(native.Pitch, native.Yaw, native.Distance, 0f);
                }
                else if (previous == CameraViewMode.Interaction || _from.HasValue)
                    _from = Projection ?? nominal;
                else
                {
                    _restorePitch = true;
                    _restoreYaw = true;
                    _from = null;
                }

                if (_from.HasValue)
                {
                    _started = now;
                    events |= CameraViewEvent.BlendStarted;
                }

                if (next == CameraViewMode.Interaction)
                    events |= CameraViewEvent.Held;
            }

            var destination = next == CameraViewMode.Interaction ? selected.WithZoom(zoom) : nominal;
            destination = new CameraPerspective(_restorePitch ? selected.Pitch : native.Pitch,
                _restoreYaw ? selected.Yaw : native.Yaw,
                destination.Distance, destination.Elevation);
            if (_from is CameraPerspective from)
            {
                var weight = BlendWeight(now - _started, duration);
                if (weight >= 1f)
                {
                    _from = null;
                    Projection = destination;
                    if (next == CameraViewMode.Gameplay)
                    {
                        ReapplyOrbit = new CameraPerspective(_restorePitch ? destination.Pitch : float.NaN,
                            _restoreYaw ? destination.Yaw : float.NaN, destination.Distance, destination.Elevation);
                    }

                    return events | CameraViewEvent.BlendEnded;
                }

                Projection = new CameraPerspective(
                    _restorePitch ? Blend(from.Pitch, destination.Pitch, weight) : native.Pitch,
                    _restoreYaw ? Blend(from.Yaw, destination.Yaw, weight, yawPeriod) : native.Yaw,
                    Blend(from.Distance, destination.Distance, weight),
                    Blend(from.Elevation, destination.Elevation, weight));
                return events;
            }

            Projection = next == CameraViewMode.Interaction ? destination : (CameraPerspective?)null;
            return events;
        }

        internal CameraPerspective? InterruptRestore()
        {
            if (!IsRestoring || (!_restoreYaw && !_restorePitch))
                return null;

            var current = Projection is CameraPerspective view
                ? new CameraPerspective(_restorePitch ? view.Pitch : float.NaN,
                    _restoreYaw ? view.Yaw : float.NaN, view.Distance, view.Elevation)
                : (CameraPerspective?)null;
            _restorePitch = false;
            _restoreYaw = false;
            return current;
        }

        internal void CompleteRestore(CameraPerspective native)
        {
            if (!ReapplyOrbit.HasValue)
                return;

            ReapplyOrbit = null;
            Projection = null;
            Capture(native);
        }

        internal void Reset()
        {
            Handoff(false);
            _scriptedHandoff = false;
            _selected = null;
        }

        internal static float BlendWeight(float elapsed, float duration)
        {
            var seconds = CameraMath.Setting(duration, DefaultDuration, 0f, MaximumDuration);
            var fraction = seconds == 0f ? 1f : (float)CameraMath.Clamp(elapsed / seconds, 0d, 1d);
            return fraction * fraction * (3f - 2f * fraction);
        }

        private static float Blend(float from, float to, float weight, float period = 0f)
        {
            if (!CameraMath.Finite(from) || !CameraMath.Finite(to))
                return to;

            var delta = to - from;
            if (period > 0f)
            {
                delta %= period;
                if (delta > period * 0.5f)
                    delta -= period;
                else if (delta < -period * 0.5f)
                    delta += period;
            }

            return from + delta * weight;
        }
    }
}
