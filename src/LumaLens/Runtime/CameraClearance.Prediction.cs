using System;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed partial class CameraClearance
    {
        private readonly LyraPrediction _prediction = new LyraPrediction();
        private Transform? _predictivePlayer, _predictiveTarget;
        private int _predictionRevision;
        private PredictionState _predictionState;
#if LUMALENS_DEV
        private readonly FeelerSample[] _feelerSamples = new FeelerSample[LyraPrediction.ChannelCount];
        private PredictionReport _predictionReport;
#endif

        internal void ResetPrediction(PredictionState reason)
        {
            _prediction.Reset();
            _predictionState = reason;
#if LUMALENS_DEV
            _predictionReport = new PredictionReport(reason);
#endif
        }

        private float Predict(OrbitClearanceResult hard, bool visibilityUnknown, float baseline, float desired,
            in OrbitCommand command, Vector3 localCenter, Vector3 extent, Transform? player, Transform? target,
            float dt, float recovery, bool enabled, float inward, int revision)
        {
            if (!enabled)
            {
                if (_predictionState != PredictionState.Disabled)
                    ResetPrediction(PredictionState.Disabled);
                return baseline;
            }
            if (revision != _predictionRevision || !ReferenceEquals(_predictivePlayer, player) ||
                !ReferenceEquals(_predictiveTarget, target))
            {
                (_predictionRevision, _predictivePlayer, _predictiveTarget) = (revision, player, target);
                ResetPrediction(PredictionState.ScopeReset);
            }
            if (!LyraPrediction.Certified(hard, desired, visibilityUnknown))
            {
                ResetPrediction(PredictionState.UnverifiedHard);
                _prediction.Begin(Time.frameCount, default);
                return baseline;
            }

            var frame = Time.frameCount;
            if (!_prediction.Begin(frame, command))
                return _prediction.Apply(desired, baseline, hard);

            var world = new CandidateWorld(this, localCenter, extent, player, target);
            var soft = _prediction.Evaluate(command, ref world, out var failed);
            _predictionState = failed ? PredictionState.QueryFailed :
                command.Valid ? PredictionState.Active : PredictionState.UnverifiedCommand;
            _prediction.Blend(desired * (1f - soft), dt, inward, recovery);
#if LUMALENS_DEV
            _predictionReport = new PredictionReport(_predictionState, soft, _prediction.Correction, command,
                _prediction.RecentPitch, _prediction.RecentYaw,
                _predictionState == PredictionState.QueryFailed ? null : _feelerSamples);
#endif
            return _prediction.Apply(desired, baseline, hard);
        }
        private struct CandidateWorld : ICandidateWorld
        {
            private readonly CameraClearance _owner;
            private readonly Vector3 _localCenter, _extent;
            private readonly Transform? _player, _target;
            private CandidatePose _lastPose;
            private OrbitClearanceResult _lastResult;
            private bool _lastUnknown;
#if LUMALENS_DEV
            private Collider? _blocker;
#endif

            internal CandidateWorld(CameraClearance owner, Vector3 localCenter, Vector3 extent, Transform? player, Transform? target) : this() =>
                (_owner, _localCenter, _extent, _player, _target) = (owner, localCenter, extent, player, target);

            public OrbitClearanceResult Query(in CandidatePose pose, out bool visibilityUnknown)
            {
                // Small remaining arcs can make two channels reach the same pose.
                if (_lastPose.Distance == pose.Distance &&
                    (_lastPose.Pivot - pose.Pivot).LengthSquared == 0f &&
                    (_lastPose.Backward - pose.Backward).LengthSquared == 0f)
                {
                    visibilityUnknown = _lastUnknown;
                    return _lastResult;
                }
                // A point-ray miss cannot certify a camera-sized pose.
                var pivot = new Vector3(pose.Pivot.X, pose.Pivot.Y, pose.Pivot.Z);
                var backward = new Vector3(pose.Backward.X, pose.Backward.Y, pose.Backward.Z);
                var rotation = Quaternion.LookRotation(-backward, Vector3.up);
                var probe = new OrbitQuery(_owner, pivot, backward, rotation * _localCenter, _extent, rotation, _player, _target);
                var visibility = probe.Visibility(pose.Distance);
                var result = OrbitClearance.Solve(ref probe, Mathf.Min(_localCenter.z, pose.Distance), pose.Distance, visibility);
                visibilityUnknown = probe.VisibilityUnknown;
                (_lastPose, _lastResult, _lastUnknown) = (pose, result, visibilityUnknown);
#if LUMALENS_DEV
                _blocker = result.Limit == OrbitLimit.Visibility ? probe.VisibilityHit.collider :
                    result.Limit == OrbitLimit.EndOverlap ? probe.PoseBlocker : probe.SweepHit.collider;
#endif
                return result;
            }

            public void Observe(int index, FeelerStatus status, int countdown, float fraction, in CandidatePose pose)
            {
#if LUMALENS_DEV
                _owner._feelerSamples[index] = new FeelerSample(status, countdown, fraction,
                    pose.Distance > 0f ? pose.Pitch : float.NaN, pose.Distance > 0f ? pose.Yaw : float.NaN,
                    status == FeelerStatus.Confirmed ? _blocker : null);
#endif
            }
        }
    }

    internal enum PredictionState { ScopeReset, Disabled, Active, UnverifiedHard, UnverifiedCommand, QueryFailed }

#if LUMALENS_DEV
    internal readonly struct FeelerSample
    {
        internal readonly FeelerStatus Status;
        internal readonly int Countdown;
        internal readonly float Fraction, Pitch, Yaw;
        internal readonly Collider? Blocker;
        internal FeelerSample(FeelerStatus status, int countdown, float fraction, float pitch, float yaw, Collider? blocker) =>
            (Status, Countdown, Fraction, Pitch, Yaw, Blocker) = (status, countdown, fraction, pitch, yaw, blocker);
    }

    internal readonly struct PredictionReport
    {
        internal readonly PredictionState State;
        internal readonly float Aggregate, Correction, Low, High, SelectedPitch, SelectedYaw, RenderedPitch, RenderedYaw, PitchStep, YawStep;
        internal readonly FeelerSample[]? Samples;
        internal PredictionReport(PredictionState state, float aggregate = float.NaN, float correction = 0f,
            OrbitCommand command = default, float pitchStep = 0f, float yawStep = 0f, FeelerSample[]? samples = null)
        {
            (State, Aggregate, Correction, Low, High, SelectedPitch, SelectedYaw, RenderedPitch, RenderedYaw, PitchStep, YawStep, Samples) =
                (state, aggregate, correction, command.Valid ? command.Low : float.NaN, command.Valid ? command.High : float.NaN,
                    command.Valid ? command.SelectedPitch : float.NaN, command.Valid ? command.SelectedYaw : float.NaN,
                    command.Valid ? command.RenderedPitch : float.NaN, command.Valid ? command.Yaw(command.Rendered) : float.NaN,
                    pitchStep, yawStep, samples);
        }
    }
#endif
}
