#if LUMALENS_DEV
using System;
using System.Diagnostics;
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
        private const int Capacity = 512;
        private const float PostCaptureSeconds = 2f;
        private static readonly string[] HookNames = Enum.GetNames(typeof(CameraHook));
        private readonly string[] _history = new string[Capacity];
        private readonly long[] _calls = new long[HookNames.Length];
        private readonly long[] _ticks = new long[HookNames.Length];
        private readonly PluginSettings _settings;
        private readonly ManualLogSource _log;
        private readonly PairedButtons? _input;
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private int _write;
        private int _count;
        private int _depth;
        private long _total;
        private long _peak;
        private long _spans;
        private float _profileAt;
        private float _sampleAt;
        private float? _saveAt;
        private bool _inputFailed;
        private bool _capturing;
        private bool _profile;
        private float _detailUntil;
        private float _nextAutoCapture;
        private int _lastDetailFrame = -1;
        internal bool Active => _capturing || Verbose || _profile;
        private bool Verbose => _settings.Verbose.Value;

        internal CameraDiagnostics(PluginSettings settings, ManualLogSource log, PairedButtons? input)
        {
            _settings = settings;
            _log = log;
            _input = input;
        }

        internal bool Detailed(float now) => Active && now < _detailUntil;

        internal void Focus(float now, float duration = 0.65f)
        {
            if (Active)
                _detailUntil = Math.Max(_detailUntil, now + duration);
        }

        internal bool SampleDue(float now)
        {
            if (!Active)
                return false;
            if (Detailed(now))
            {
                if (_lastDetailFrame == Time.frameCount)
                    return false;
                _lastDetailFrame = Time.frameCount;
                return true;
            }
            if (now < _sampleAt)
                return false;
            _sampleAt = now + 0.25f;
            return true;
        }

        internal void RetainDiscontinuity(float now, string source, float degrees)
        {
            if (!Active || now < _nextAutoCapture)
                return;
            _nextAutoCapture = now + 12f;
            Focus(now);
            Event($"Large heading change ({source}): {degrees:F1}° in one frame.");
            if (_capturing && !_saveAt.HasValue)
                _saveAt = now + 0.8f;
        }

        internal void Event(string message, bool routine = false)
        {
            if (_capturing || _saveAt.HasValue)
            {
                _history[_write] = FormattableString.Invariant($"[{Time.realtimeSinceStartup:F3}s f{Time.frameCount}] {message}");
                _write = (_write + 1) % Capacity;
                _count = Math.Min(_count + 1, Capacity);
            }

            if (Verbose && !routine)
                _log.LogInfo(message);
        }

        internal void Tick()
        {
            var now = Time.realtimeSinceStartup;
            if (_capturing && !_settings.CaptureCameraHistory.Value && !_saveAt.HasValue)
                ClearHistory();
            _capturing = _settings.CaptureCameraHistory.Value;
            if (_profile != _settings.ProfileCamera.Value)
            {
                _profile = _settings.ProfileCamera.Value;
                ResetProfile(now);
            }

            if (_capturing && !_inputFailed && _input != null && Application.isFocused)
            {
                try
                {
                    if (_input.CapturePressed(_settings.CameraCaptureKey.Value) && !_saveAt.HasValue)
                    {
                        Event("Incident capture triggered.");
                        _saveAt = now + PostCaptureSeconds;
                    }
                }
                catch (Exception error)
                {
                    _inputFailed = true;
                    _log.LogWarning($"Development capture hotkey unavailable: {error.Message}");
                }
            }

            if (_profile && now >= _profileAt)
                ReportProfile(now);
            if (_saveAt.HasValue && now >= _saveAt.Value)
                SaveCapture();
        }

        internal void Flush()
        {
            if (_saveAt.HasValue)
                SaveCapture();
        }

        private void ClearHistory()
        {
            Array.Clear(_history, 0, Capacity);
            _count = _write = 0;
        }

        private void SaveCapture()
        {
            _saveAt = null;
            try
            {
                var directory = Path.Combine(Paths.BepInExRootPath, "LumaLens-Captures");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"LumaLens-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-UTC.log");
                using var writer = new StreamWriter(path);
                writer.WriteLine($"Luma Lens {Plugin.Version} ({Plugin.BuildType}) | {Application.productName} {Application.version} | Unity {Application.unityVersion}");
                for (var index = 0; index < _count; index++)
                    writer.WriteLine(_history[(_write - _count + index + Capacity) % Capacity]);
                _log.LogInfo($"Camera incident history saved to {path}");
            }
            catch (Exception error)
            {
                _log.LogWarning($"Could not save camera incident history: {error.Message}");
            }
            if (!_capturing)
                ClearHistory();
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
