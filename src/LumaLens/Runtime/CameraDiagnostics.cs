#if LUMALENS_DEV
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal enum CameraHook
    {
        Update, FixedUpdate, Control, Trace, Finalize, Distance, Pitch, Yaw, PitchLimit, Terrain, Origin, Render, RenderEnd, Sample, Clearance
    }

    internal sealed class CameraDiagnostics
    {
        private static readonly string[] HookNames = Enum.GetNames(typeof(CameraHook));
        private readonly long[] _calls = new long[HookNames.Length];
        private readonly long[] _ticks = new long[HookNames.Length];
        private readonly PluginSettings _settings;
        private readonly ManualLogSource _log;
        private PairedButtons? _input;
        private DiagnosticSession? _session;
        private SessionVisuals? _visuals;
        private readonly ConfigFile _config;
        private readonly Dictionary<int, (Collider collider, int id, Bounds bounds, Quaternion rotation, Vector3 scale, int layer, Vector3 shape, int mesh)> _colliders =
            new Dictionary<int, (Collider, int, Bounds, Quaternion, Vector3, int, Vector3, int)>();
        private Type? _recastType;
        private int _colliderSequence;
        private int _displayedFrame = -1;
        private int _lastCameraFrame = -1;
        private Pose? _displayed;
        private string _displayCamera = "unavailable";
        private float _lastFov;
        private float _lastAspect;
        private float _lastNear;
        private Matrix4x4 _lastProjection;
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private int _depth;
        private long _total;
        private long _peak;
        private long _spans;
        private float _profileAt;
        private float _sampleAt;
        private bool _inputFailed;
        private bool _profile;
        private float _detailUntil;
        private float _nextAutoCapture;
        internal bool Active => _session?.Active == true || Verbose || _profile;
        private bool Verbose => _settings.Verbose.Value;

        internal CameraDiagnostics(PluginSettings settings, ManualLogSource log, ConfigFile config)
        {
            _settings = settings;
            _log = log;
            _config = config;
            if (!settings.CaptureCameraHistory.Value)
                return;
            try
            {
                var manifest = $"{{\"version\":{DiagnosticJson.S(Plugin.Version)},\"game\":{DiagnosticJson.S(Application.productName)},\"" +
                    $"gameVersion\":{DiagnosticJson.S(Application.version)},\"unity\":{DiagnosticJson.S(Application.unityVersion)}," +
                    $"\"utc\":{DiagnosticJson.S(DateTime.UtcNow.ToString("O"))},\"realtime\":{DiagnosticJson.N(Time.realtimeSinceStartup)}}}";
                _session = new DiagnosticSession(Path.Combine(Paths.BepInExRootPath, "LumaLens-Sessions"),
                    settings.CaptureVisualMiB.Value, manifest);
                _visuals = new SessionVisuals(_session);
                config.SettingChanged += SettingsChanged;
                config.ConfigReloaded += SettingsChanged;
                log.LogEvent += RelevantLog;
                SnapshotSettings();
            }
            catch (Exception error)
            {
                _log.LogWarning($"Luma Lens could not start a diagnostic session: {error.Message}");
            }
        }

        internal bool HasSession => _session?.Active == true;

        internal void AttachInput(PairedButtons? input) => _input = input;

        internal bool Detailed(float now) => Active && now < _detailUntil;

        internal void Focus(float now, float duration = 1.5f)
        {
            if (!Active)
                return;
            if (now >= _detailUntil)
            {
                _visuals?.Prioritize(now);
                _sampleAt = now;
            }
            _detailUntil = Math.Max(_detailUntil, now + duration);
        }

        internal bool SampleDue(float now)
        {
            if (!Active || (now < _sampleAt && !(_settings.CaptureVisuals.Value && _visuals?.Due(now) == true)))
                return false;
            _sampleAt = now + (Detailed(now) ? 0.055f : 0.125f);
            return true;
        }

        internal void RetainDiscontinuity(float now, string source, float degrees)
        {
            if (!Active || now < _nextAutoCapture)
                return;
            _nextAutoCapture = now + 4f;
            Focus(now, 2f);
            Event($"Large heading change ({source}): {degrees:F1}° in one frame.");
        }

        internal void Event(string message, bool routine = false)
        {
            if (_session != null)
                Record(routine ? "detail" : "event", "\"message\":" + DiagnosticJson.S(message), !routine);
            if (Verbose && !routine)
                _log.LogInfo(message);
        }

        internal void Record(string kind, string fields, bool index = false, int colliderId = 0)
        {
            var frame = Time.frameCount;
            if (kind == "camera")
                _lastCameraFrame = frame;
            _session?.Record(kind, fields, frame, Time.realtimeSinceStartup, index, colliderId);
        }

        internal void Shown(Camera camera, Pose pose)
        {
            if (!HasSession)
                return;
            var fov = camera.fieldOfView;
            var aspect = camera.aspect;
            var near = camera.nearClipPlane;
            var projection = camera.nonJitteredProjectionMatrix;
            if (Math.Abs(fov - _lastFov) > 0.5f || Math.Abs(aspect - _lastAspect) > 0.01f || Math.Abs(near - _lastNear) > 0.005f ||
                Math.Abs(projection.m02 - _lastProjection.m02) > 0.003f || Math.Abs(projection.m12 - _lastProjection.m12) > 0.003f)
            {
                (_lastFov, _lastAspect, _lastNear, _lastProjection) = (fov, aspect, near, projection);
                Focus(Time.realtimeSinceStartup);
                Record("projection", $"\"fov\":{DiagnosticJson.N(fov)},\"aspect\":{DiagnosticJson.N(aspect)},\"near\":{DiagnosticJson.N(near)}," +
                    $"\"viewport\":[{camera.pixelWidth},{camera.pixelHeight}],\"matrix\":[{string.Join(",", Enumerable.Range(0, 16).Select(i => DiagnosticJson.N(projection[i])))}]", true);
            }
            if (_displayedFrame != Time.frameCount)
                _displayCamera = camera.name;
            _displayedFrame = Time.frameCount;
            _displayed = pose;
        }

        internal void CaptureDisplayedFrame()
        {
            if (!_settings.CaptureVisuals.Value || _visuals == null || !HasSession)
                return;
            var frame = Time.frameCount;
            var now = Time.realtimeSinceStartup;
            var known = _displayedFrame == frame;
            _visuals.Capture(frame, now, _lastCameraFrame, known ? _displayed : null, known ? _displayCamera : "unverified screen",
                Detailed(now), (int)_settings.CaptureVisualWidth.Value);
        }

        internal int ColliderId(Collider? collider)
        {
            if (!HasSession || collider == null)
                return 0;
            var key = collider.GetInstanceID();
            var knownCollider = _colliders.TryGetValue(key, out var known);
            var bounds = collider.bounds;
            var transform = collider.transform;
            var rotation = transform.rotation;
            var scale = transform.lossyScale;
            var layer = collider.gameObject.layer;
            var dimensions = collider switch
            {
                BoxCollider box => box.size,
                SphereCollider sphere => new Vector3(sphere.radius, 0f, 0f),
                CapsuleCollider capsule => new Vector3(capsule.radius, capsule.height, capsule.direction),
                MeshCollider mesh => new Vector3(mesh.convex ? 1f : 0f, (int)mesh.cookingOptions, 0f),
                _ => Vector3.zero
            };
            var meshId = collider is MeshCollider { sharedMesh: Mesh sourceMesh } ? sourceMesh.GetInstanceID() : 0;
            if (knownCollider && ReferenceEquals(known.collider, collider) &&
                (known.bounds.center - bounds.center).sqrMagnitude < 0.0004f &&
                (known.bounds.size - bounds.size).sqrMagnitude < 0.0004f &&
                Quaternion.Angle(known.rotation, rotation) < 1f && (known.scale - scale).sqrMagnitude < 0.0004f &&
                known.layer == layer && known.shape == dimensions && known.mesh == meshId)
                return known.id;
            if (!knownCollider && _colliders.Count >= 4096)
                return 0;

            var id = ++_colliderSequence;
            _colliders[key] = (collider, id, bounds, rotation, scale, layer, dimensions, meshId);
            var parts = new List<string>(8);
            for (var node = collider.transform; node != null && parts.Count < 8; node = node.parent)
                parts.Add(node.name);
            parts.Reverse();
            var renderer = collider.GetComponent<Renderer>() ?? transform.parent?.GetComponent<Renderer>();
            var materials = renderer != null ? renderer.sharedMaterials.Take(6).Select(x => x != null ? x.shader.name : "") : Array.Empty<string>();
            var components = collider.GetComponents<Component>().Where(x => x != null).Take(16).Select(x => x.GetType().Name);
            var shape = collider switch
            {
                BoxCollider box => $"\"primitive\":\"box\",\"center\":{DiagnosticJson.V(box.center)},\"size\":{DiagnosticJson.V(box.size)}",
                SphereCollider sphere => $"\"primitive\":\"sphere\",\"center\":{DiagnosticJson.V(sphere.center)},\"radius\":{DiagnosticJson.N(sphere.radius)}",
                CapsuleCollider capsule => $"\"primitive\":\"capsule\",\"center\":{DiagnosticJson.V(capsule.center)},\"axis\":{capsule.direction},\"radius\":{DiagnosticJson.N(capsule.radius)},\"height\":{DiagnosticJson.N(capsule.height)}",
                _ => "\"primitive\":\"bounds only\""
            };
            _recastType ??= GameTypes.Exact("AstarPathfindingProject", "Pathfinding.RecastMeshObj");
            var recast = _recastType == null ? null : collider.GetComponent(_recastType);
            var navigation = recast == null ? "null" : "{" + string.Join(",", new[] { "mode", "geometrySource", "includeInScan", "solid" }
                .Select(field => $"{DiagnosticJson.S(field)}:{DiagnosticJson.S(_recastType!.GetField(field)?.GetValue(recast)?.ToString())}")) + "}";
            Record("collider", $"\"id\":{id},\"priorId\":{known.id},\"kind\":{DiagnosticJson.S(collider.GetType().Name)},\"path\":{DiagnosticJson.S(string.Join("/", parts))}," +
                $"\"layer\":{layer},\"layerName\":{DiagnosticJson.S(LayerMask.LayerToName(layer))},\"recast\":{navigation}," +
                $"\"boundsCenter\":{DiagnosticJson.V(bounds.center)},\"boundsSize\":{DiagnosticJson.V(bounds.size)}," +
                $"\"position\":{DiagnosticJson.V(transform.position)},\"rotation\":{DiagnosticJson.Q(transform.rotation)},\"scale\":{DiagnosticJson.V(transform.lossyScale)}," +
                $"\"renderer\":{DiagnosticJson.S(renderer != null ? renderer.name : null)},\"shaders\":[{string.Join(",", materials.Select(DiagnosticJson.S))}]," +
                $"\"components\":[{string.Join(",", components.Select(DiagnosticJson.S))}],{shape}", colliderId: id);
            return id;
        }

        internal void Tick()
        {
            var now = Time.realtimeSinceStartup;
            if (_profile != _settings.ProfileCamera.Value)
            {
                _profile = _settings.ProfileCamera.Value;
                ResetProfile(now);
            }
            if (HasSession && !_inputFailed && _input != null && Application.isFocused)
            {
                try
                {
                    if (_input.CapturePressed(_settings.CameraCaptureKey.Value))
                    {
                        Focus(now, 2f);
                        Record("bookmark", "\"message\":\"Manual bookmark\"", true);
                    }
                }
                catch (Exception error)
                {
                    _inputFailed = true;
                    _log.LogWarning($"Development bookmark unavailable: {error.Message}");
                }
            }
            if (_profile && now >= _profileAt)
                ReportProfile(now);
        }

        internal void Close()
        {
            _config.SettingChanged -= SettingsChanged;
            _config.ConfigReloaded -= SettingsChanged;
            _log.LogEvent -= RelevantLog;
            _visuals?.Close();
            _session?.Close();
        }

        private void SettingsChanged(object sender, EventArgs args)
        {
            if (Environment.CurrentManagedThreadId == _thread)
                SnapshotSettings();
        }

        private void SnapshotSettings() =>
            Record("config", "\"values\":{" + string.Join(",", _config.Select(item =>
                DiagnosticJson.S(item.Key.Section + "." + item.Key.Key) + ":" + DiagnosticJson.S(item.Value.GetSerializedValue()))) + "}");

        private void RelevantLog(object sender, LogEventArgs args)
        {
            // A logger may call this from a worker. Unity's clock is main-thread only.
            if (Environment.CurrentManagedThreadId == _thread)
                Record("log", $"\"level\":{DiagnosticJson.S(args.Level.ToString())},\"message\":{DiagnosticJson.S(args.Data?.ToString())}");
        }

        internal Measurement Measure(CameraHook hook)
        {
            if (!_profile || Environment.CurrentManagedThreadId != _thread)
                return default;
            _calls[(int)hook]++;
            _depth++;
            return new Measurement(this, hook, Stopwatch.GetTimestamp());
        }

        internal readonly struct Measurement : IDisposable
        {
            private readonly CameraDiagnostics? _owner;
            private readonly CameraHook _hook;
            private readonly long _started;

            internal Measurement(CameraDiagnostics owner, CameraHook hook, long started) =>
                (_owner, _hook, _started) = (owner, hook, started);

            public void Dispose()
            {
                if (_owner == null)
                    return;
                var ticks = Stopwatch.GetTimestamp() - _started;
                _owner._ticks[(int)_hook] += ticks;
                if (--_owner._depth == 0)
                {
                    _owner._total += ticks;
                    _owner._peak = Math.Max(_owner._peak, ticks);
                    _owner._spans++;
                }
            }
        }

        private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private void ReportProfile(float now)
        {
            var hooks = new System.Text.StringBuilder();
            for (var index = 0; index < _calls.Length; index++)
                if (_calls[index] > 0)
                    hooks.Append($" {HookNames[index]}={_calls[index]}/{Milliseconds(_ticks[index]):F2}ms");

            var average = _spans > 0 ? Milliseconds(_total) / _spans : 0d;
            var peak = Milliseconds(_peak);
            var summary = $"Camera profiler (mod code only): total={Milliseconds(_total):F2}ms, avg/hook={average:F3}ms, " +
                $"peak={peak:F3}ms{(peak >= 2d ? " (slow hook)" : "")}. Calls/inclusive time:{hooks}";
            _log.LogInfo(summary);
            Event(summary, routine: true);
            ResetProfile(now);
        }

        private void ResetProfile(float now)
        {
            Array.Clear(_calls, 0, _calls.Length);
            Array.Clear(_ticks, 0, _ticks.Length);
            _total = _peak = _spans = 0;
            _profileAt = now + 5f;
        }
    }
}
#endif
