using System;
using BepInEx.Logging;
using LumaLens.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace LumaLens.Runtime
{
    // The native tracking controller owns its real transform throughout Update and all traces.
    // Only the verified renderer borrows an interpolated pose between its render callbacks.
    internal sealed class ActivityCameraTransition
    {
        private readonly ManualLogSource _log;
        private readonly CameraClearance _clearance;
        private readonly Vector3[] _corners = new Vector3[4];
        private Camera? _camera;
        private Pose? _shown;
        private Pose? _original;
        private Pose _applied;
        private Pose _from;
        private float _start;
        private float _duration;
        private float _lastRenderAt;
        private bool _recovering;
        private bool _nativeOrientation;
        private bool _returning;
        private Transform? _player;
        private Transform? _target;
        private int _blockers = Physics.DefaultRaycastLayers;
        private readonly RaycastHit[] _hits = new RaycastHit[24];
        private readonly Collider[] _overlaps = new Collider[24];
#if LUMALENS_DEV
        private readonly CameraDiagnostics _diagnostics;
        private string _direction = "";
        internal Pose? Displayed => _shown;
#endif

        internal bool Blending => _duration > 0f;

        internal ActivityCameraTransition(ManualLogSource log, CameraClearance clearance
#if LUMALENS_DEV
            , CameraDiagnostics diagnostics
#endif
            )
        {
            _log = log;
            _clearance = clearance;
#if LUMALENS_DEV
            _diagnostics = diagnostics;
#endif
        }

        internal void Watch(Camera? camera)
        {
            if (ReferenceEquals(camera, _camera))
                return;

            if (!ReferenceEquals(_camera, null))
            {
                Camera.onPreCull -= BuiltInBegin;
                Camera.onPostRender -= BuiltInEnd;
                RenderPipelineManager.beginCameraRendering -= PipelineBegin;
                RenderPipelineManager.endCameraRendering -= PipelineEnd;
            }
            Cancel("renderer changed");
            _camera = camera;
            _shown = null;
            _player = _target = null;
            if (camera == null)
                return;

            Camera.onPreCull += BuiltInBegin;
            Camera.onPostRender += BuiltInEnd;
            RenderPipelineManager.beginCameraRendering += PipelineBegin;
            RenderPipelineManager.endCameraRendering += PipelineEnd;
        }

        internal void TrackSubjects(Transform? player, Transform? target, int blockers) =>
            (_player, _target, _blockers) = (player, target, blockers);

        internal void AlignWithNativeInput()
        {
            if (Blending)
                _nativeOrientation = true;
        }

        internal void Start(float now, float duration, bool returning)
        {
            Cancel("new destination");
            if (_camera == null || !(_shown is Pose from))
                return;
            _from = from;
            _returning = returning;
            _start = _lastRenderAt = now;
            _recovering = _nativeOrientation = false;
            _duration = CameraMath.Setting(duration, CameraContinuity.DefaultDuration, 0f, CameraContinuity.MaximumDuration);
#if LUMALENS_DEV
            _direction = returning ? "return to gameplay" : "hand off to activity";
            if (_duration > 0f && _diagnostics.Active)
                _diagnostics.Event($"Transition began ({_direction}); duration={_duration:F3}s, from={_from.position}/{_from.rotation}.");
#endif
        }

        internal void Cancel(string reason)
        {
            Restore();
#if LUMALENS_DEV
            if (_duration > 0f && _diagnostics.Active)
                _diagnostics.Event($"Transition interrupted ({_direction}): {reason}.");
#endif
            _duration = 0f;
        }

        private void BuiltInBegin(Camera camera)
        {
            if (GraphicsSettings.currentRenderPipeline == null)
                Begin(camera);
        }

        private void BuiltInEnd(Camera camera)
        {
            if (GraphicsSettings.currentRenderPipeline == null)
                End(camera);
        }

        private void PipelineBegin(ScriptableRenderContext context, Camera camera) => Begin(camera);
        private void PipelineEnd(ScriptableRenderContext context, Camera camera) => End(camera);

        private void Begin(Camera camera)
        {
            if (camera != _camera || _original.HasValue || _duration <= 0f)
                return;
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.Render);
#endif
            try
            {
                var now = Time.realtimeSinceStartup;
                var elapsed = now - _start;
                var delta = Mathf.Max(now - _lastRenderAt, 0.001f);
                _lastRenderAt = now;
                var weight = CameraContinuity.BlendWeight(elapsed, _duration);
                var transform = camera.transform;
                var native = new Pose(transform.position, transform.rotation);
                var previous = _shown ?? _from;
                var ideal = Vector3.Lerp(_from.position, native.position, weight);
                var radius = _returning ? CameraClearance.NearPlaneRadius(camera, _corners) :
                    Mathf.Clamp(camera.nearClipPlane * 0.5f, 0.05f, 0.18f);
                var desired = _recovering ? Vector3.Lerp(previous.position, ideal,
                    1f - Mathf.Exp(-delta / Mathf.Max(0.025f, _duration * 0.15f))) : ideal;
                var position = Advance(previous.position, desired, radius, out var hit, out var saturated);
                var blocked = hit != null || saturated;
                _recovering |= blocked;

                // A blocked segment first advances to its clearance, then tries the
                // tangent on the following frame. Disconnected paths must eventually
                // use the native camera, whose own visibility and collision remain active.
                var atDestination = (position - native.position).sqrMagnitude < 0.0025f && !blocked;
                var expired = elapsed >= _duration + Mathf.Clamp(_duration, 0.18f, 0.5f);
#if LUMALENS_DEV
                if (_diagnostics.Detailed(now))
                    _diagnostics.Event($"Presentation blend ({_direction}); t={elapsed:F3}s, weight={weight:F3}, " +
                        $"radius={radius:F3}, mask=0x{QueryMask:X}, collider={hit?.name ?? "clear"}, layer={hit?.gameObject.layer}, saturated={saturated}, " +
                        $"nativeInput={_nativeOrientation}, from={previous.position:F3}, desired={desired:F3}, " +
                        $"safe={position:F3}, native={native.position:F3}.", routine: true);
#endif
                if ((weight >= 1f && atDestination) || expired)
                {
                    _duration = 0f;
#if LUMALENS_DEV
                    if (_diagnostics.Active)
                        _diagnostics.Event(expired && !atDestination
                            ? $"Transition ended at the native pose ({_direction}); collision recovery timed out after {elapsed:F3}s."
                            : $"Transition completed ({_direction}); elapsed={elapsed:F3}s.");
#endif
                    return;
                }

                var rotation = _nativeOrientation || weight >= 1f
                    ? native.rotation : BlendHeading(_from.rotation, native.rotation, weight);
                var next = new Pose(position, rotation);

                _original = native;
                _applied = next;
                transform.SetPositionAndRotation(next.position, next.rotation);
            }
            catch (Exception error)
            {
                Cancel("render callback failed");
                _log.LogWarning($"Activity camera blend ended after a render compatibility error: {error.Message}");
            }
        }

        private static Quaternion BlendHeading(Quaternion from, Quaternion to, float weight)
        {
            // The game's LookAt uses world up. Blending the level heading and
            // elevation separately also avoids pitching through the pole when
            // returning from a genuinely different native heading.
            var forward = from * Vector3.forward;
            var destination = to * Vector3.forward;
            var pitch = FramingSettings.ViewingAngle(forward.x, forward.y, forward.z);
            var nextPitch = FramingSettings.ViewingAngle(destination.x, destination.y, destination.z);
            return Quaternion.Euler(Mathf.Clamp(Mathf.Lerp(pitch, nextPitch, weight), -89.9f, 89.9f),
                Mathf.LerpAngle(Heading(from), Heading(to), weight), 0f);
        }

        private static float Heading(Quaternion rotation)
        {
            var right = rotation * Vector3.right;
            return Mathf.Atan2(-right.z, right.x) * Mathf.Rad2Deg;
        }

        private int QueryMask => _returning && _clearance.Mask != 0 ? _clearance.Mask : _blockers;

        private Vector3 Advance(Vector3 from, Vector3 desired, float radius, out Collider? obstruction, out bool saturated)
        {
            var position = Sweep(from, desired, radius, out var contact, out saturated);
            obstruction = contact.collider;
            if (saturated)
                return from;
            if (obstruction != null)
            {
                var tangent = Vector3.ProjectOnPlane(desired - position, contact.normal);
                position = Sweep(position, position + tangent, radius, out _, out saturated);
            }

            var count = Physics.OverlapSphereNonAlloc(position, radius, _overlaps,
                QueryMask, QueryTriggerInteraction.Ignore);
            if (count == _overlaps.Length)
            {
                saturated = true;
                return from;
            }
            for (var i = 0; i < count; i++)
            {
                if (Ignored(_overlaps[i]))
                    continue;
                obstruction = _overlaps[i];
                return from;
            }
            return position;
        }

        private Vector3 Sweep(Vector3 from, Vector3 to, float radius, out RaycastHit nearest, out bool saturated)
        {
            nearest = default;
            saturated = false;
            var offset = to - from;
            var length = offset.magnitude;
            if (length < 0.001f)
                return from;

            var direction = offset / length;
            var count = Physics.SphereCastNonAlloc(from, radius, direction, _hits, length,
                QueryMask, QueryTriggerInteraction.Ignore);
            if (count == _hits.Length)
            {
                saturated = true;
                return from;
            }
            var clearance = length;
            for (var i = 0; i < count; i++)
            {
                var hit = _hits[i];
                if (hit.distance >= clearance || Ignored(hit.collider))
                    continue;
                clearance = hit.distance;
                nearest = hit;
            }

            return nearest.collider != null ? from + direction * Mathf.Max(0f, clearance - 0.012f) : to;
        }

        private bool Ignored(Collider collider)
        {
            if (_returning && _clearance.Mask != 0)
                return _clearance.Ignore(collider, _player, _target);
            if (collider == null)
                return true;
            var subject = collider.transform;
            return (_player != null && subject.IsChildOf(_player)) || (_target != null && subject.IsChildOf(_target));
        }

        private void End(Camera camera)
        {
            if (camera != _camera)
                return;
#if LUMALENS_DEV
            using var profile = _diagnostics.Measure(CameraHook.RenderEnd);
#endif
            var transform = camera.transform;
            _shown = new Pose(transform.position, transform.rotation);
            Restore();
#if LUMALENS_DEV
            _diagnostics.Shown(camera, _shown.Value);
#endif
        }

        internal void Restore()
        {
            if (!(_original is Pose original))
                return;

            _original = null;
            if (_camera == null)
                return;
            var transform = _camera.transform;
            // Another render callback can own either component after our callback.
            var position = transform.position == _applied.position ? original.position : transform.position;
            var rotation = transform.rotation == _applied.rotation ? original.rotation : transform.rotation;
            transform.SetPositionAndRotation(position, rotation);
        }
    }
}
