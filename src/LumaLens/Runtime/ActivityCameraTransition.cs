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
        private Camera? _camera;
        private Pose? _shown;
        private Pose? _original;
        private Pose _applied;
        private Pose _from;
        private float _start;
        private float _duration;
#if LUMALENS_DEV
        private readonly CameraDiagnostics _diagnostics;
        private string _direction = "";
        internal Pose? Displayed => _shown;
#endif

        internal bool Blending => _duration > 0f;

        internal ActivityCameraTransition(ManualLogSource log
#if LUMALENS_DEV
            , CameraDiagnostics diagnostics
#endif
            )
        {
            _log = log;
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
            if (camera == null)
                return;

            Camera.onPreCull += BuiltInBegin;
            Camera.onPostRender += BuiltInEnd;
            RenderPipelineManager.beginCameraRendering += PipelineBegin;
            RenderPipelineManager.endCameraRendering += PipelineEnd;
        }

        internal void Start(float now, float duration, bool returning)
        {
            Cancel("new destination");
            if (_camera == null || !(_shown is Pose from))
                return;
            _from = from;
            _start = now;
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
                var elapsed = Time.realtimeSinceStartup - _start;
                var weight = CameraContinuity.BlendWeight(elapsed, _duration);
                if (weight >= 1f)
                {
                    _duration = 0f;
#if LUMALENS_DEV
                    if (_diagnostics.Active)
                        _diagnostics.Event($"Transition completed ({_direction}); elapsed={elapsed:F3}s.");
#endif
                    return;
                }

                var transform = camera.transform;
                var native = new Pose(transform.position, transform.rotation);
                var next = new Pose(Vector3.Lerp(_from.position, native.position, weight),
                    Quaternion.Slerp(_from.rotation, native.rotation, weight));

                // The live destination has already passed the game's collision handling. Guard
                // the extra presentation path without altering the game's own physics inputs.
                var offset = next.position - native.position;
                var distance = offset.magnitude;
                var radius = Mathf.Clamp(camera.nearClipPlane, 0.08f, 0.3f);
                if (distance > 0.001f &&
                    (Physics.CheckSphere(next.position, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                     Physics.SphereCast(native.position, radius, offset / distance, out _, distance,
                         Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)))
                {
                    Cancel("presentation path obstructed");
                    return;
                }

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
