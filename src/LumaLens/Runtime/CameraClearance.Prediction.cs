using System;
using System.Collections.Generic;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed partial class CameraClearance
    {
        private readonly LyraPrediction _prediction = new LyraPrediction();
        private readonly List<CharacterController> _controllers = new List<CharacterController>();
        private Transform? _bodyOwner;
        private Transform? _bodyTarget;
        private Collider? _body;
        private int _bodyRetryFrame;
        private int _predictionRevision;
        private PredictionState _predictionState;
#if LUMALENS_DEV
        private readonly FeelerSample[] _feelerSamples = new FeelerSample[LyraPrediction.ChannelCount];
        private PredictionReport _predictionReport;
#endif

        private void ResetPrediction(PredictionState reason)
        {
            _prediction.Reset();
            _predictionState = reason;
#if LUMALENS_DEV
            Array.Clear(_feelerSamples, 0, _feelerSamples.Length);
            _predictionReport = new PredictionReport(reason);
#endif
        }

        private float Predict(OrbitClearanceResult hard, bool visibilityUnknown, float baseline, float desired,
            Vector3 pivot, Vector3 cameraPosition, Vector3 cameraRight, Transform? player, Transform? target,
            float dt, float recovery, bool enabled, float inward, int revision)
        {
            if (revision != _predictionRevision)
            {
                _predictionRevision = revision;
                ResetPrediction(PredictionState.ConfigurationChanged);
            }
            if (!enabled)
            {
                if (_predictionState != PredictionState.Disabled)
                    ResetPrediction(PredictionState.Disabled);
                return baseline;
            }

            var frame = Time.frameCount;
            if (!LyraPrediction.Certified(hard, desired, visibilityUnknown))
                return Fallback(PredictionState.UnverifiedHard, frame, baseline);

            // Native may place the camera several times in a frame. Reapply the
            // current hard interval even when the soft state has already advanced.
            if (!_prediction.BeginFrame(frame))
                return CameraMath.Finite(_prediction.AppliedFraction)
                    ? _prediction.Apply(_prediction.AppliedFraction, desired, hard.Distance, hard.ClearStart)
                    : baseline;

            var previousBody = _body;
            var body = FindBody(player, target, frame);
            if (body == null)
                return Fallback(PredictionState.MissingBody, frame, baseline);
            if (!ReferenceEquals(previousBody, body) && CameraMath.Finite(_prediction.AppliedFraction))
                ResetPrediction(PredictionState.BodyChanged);
            if (!TryAnchor(body, pivot, cameraPosition, out var anchor, out var probeRadius))
                return Fallback(PredictionState.InvalidBodyGeometry, frame, baseline);

            var anchorState = VerifyAnchor(body, anchor, probeRadius, player, target);
            if (anchorState != PredictionState.Active)
                return Fallback(anchorState, frame, baseline, body, anchor);

            var ray = cameraPosition - anchor;
            var length = ray.magnitude;
            if (!CameraMath.Finite(length) || length <= ContactSkin)
                return Fallback(PredictionState.InvalidRay, frame, baseline, body, anchor);

            var forward = ray / length;
            var right = Vector3.Cross(Vector3.up, forward);
            if (right.sqrMagnitude < 1e-6f)
            {
                right = cameraRight - forward * Vector3.Dot(cameraRight, forward);
                if (right.sqrMagnitude < 1e-6f)
                    right = Vector3.Cross(Vector3.forward, forward);
            }
            right.Normalize();
            var up = Vector3.Cross(forward, right);

            var prior = CameraMath.Finite(_prediction.AppliedFraction) ? _prediction.AppliedFraction : baseline / desired;
            var observation = new LyraPrediction.Frame(prior, hard.Distance / desired);
            for (var index = 1; index < LyraPrediction.ChannelCount; index++)
            {
                var status = FeelerStatus.Skipped;
                var fraction = 1f;
                Collider? blocker = null;
                if (_prediction.TraceDue(index))
                {
                    var channel = LyraPrediction.Channel(index);
                    var direction = (forward * channel.Forward + right * channel.Right + up * channel.Up).normalized;
                    status = TraceFeeler(anchor, direction, length, player, target, out var distance, out blocker);
                    if (status == FeelerStatus.Hit)
                    {
                        _prediction.AcceptHit(index);
                        fraction = LyraPrediction.HitFraction(distance, length, ContactSkin);
                    }
                    observation.Observe(fraction);
                }
#if LUMALENS_DEV
                _feelerSamples[index] = new FeelerSample(status, _prediction.Countdown(index), fraction, blocker);
#endif
            }
#if LUMALENS_DEV
            _predictionReport = new PredictionReport(PredictionState.Active, _predictionState, anchor, body,
                observation.Aggregate, observation.Soft, _feelerSamples);
#endif
            _predictionState = PredictionState.Active;
            return _prediction.Apply(observation.Blend(dt, inward, recovery), desired, hard.Distance, hard.ClearStart);
        }

        private float Fallback(PredictionState reason, int frame, float baseline, Collider? body = null, Vector3 anchor = default)
        {
            _prediction.Invalidate(frame);
#if LUMALENS_DEV
            _predictionReport = new PredictionReport(reason, _predictionState, anchor, body);
#endif
            _predictionState = reason;
            return baseline;
        }

        private Collider? FindBody(Transform? player, Transform? target, int frame)
        {
            if (player == null)
                return null;
            if (!ReferenceEquals(_bodyOwner, player) || !ReferenceEquals(_bodyTarget, target))
            {
                (_bodyOwner, _bodyTarget) = (player, target);
                _body = null;
                _bodyRetryFrame = frame;
            }
            if (Usable(_body) && _body!.transform.IsChildOf(player))
                return _body;
            if (frame < _bodyRetryFrame)
                return null;

            _bodyRetryFrame = frame + 60;
            _body = player.GetComponent<CharacterController>();
            if (Usable(_body))
                return _body;

            // Match the framing lookup, but a child controller is only a body
            // candidate if it is the sole active controller owned by this player.
            player.GetComponentsInChildren(false, _controllers);
            CharacterController? sole = null;
            var ambiguous = false;
            foreach (var controller in _controllers)
            {
                if (!Usable(controller))
                    continue;
                if (sole != null)
                    ambiguous = true;
                sole = controller;
            }
            _controllers.Clear();
            _body = !ambiguous ? sole : null;
            if (_body != null)
                return _body;

            _body = player.GetComponent<CapsuleCollider>();
            if (!Usable(_body) && target != null && target.IsChildOf(player))
                _body = target.GetComponent<CapsuleCollider>();
            return Usable(_body) ? _body : null;
        }

        private static bool Usable(Collider? body) =>
            body != null && body.enabled && !body.isTrigger && body.gameObject.activeInHierarchy;

        private static bool TryAnchor(Collider body, Vector3 pivot, Vector3 cameraPosition, out Vector3 anchor, out float probeRadius)
        {
            anchor = default;
            probeRadius = 0f;
            Vector3 center;
            float radius;
            float height;
            int direction;
            if (body is CharacterController controller)
                (center, radius, height, direction) = (controller.center, controller.radius, controller.height, 1);
            else if (body is CapsuleCollider capsule)
                (center, radius, height, direction) = (capsule.center, capsule.radius, capsule.height, capsule.direction);
            else
                return false;

            var transform = body.transform;
            var scale = transform.lossyScale;
            var x = Mathf.Abs(scale.x);
            var y = Mathf.Abs(scale.y);
            var z = Mathf.Abs(scale.z);
            var localAxis = direction == 0 ? Vector3.right : direction == 1 ? Vector3.up : Vector3.forward;
            var axis = transform.TransformDirection(localAxis).normalized;
            var axialScale = direction == 0 ? x : direction == 1 ? y : z;
            radius *= direction == 0 ? Mathf.Max(y, z) : direction == 1 ? Mathf.Max(x, z) : Mathf.Max(x, y);
            var half = height * axialScale * 0.5f;
            var aim = (cameraPosition - pivot).normalized;
            center = transform.TransformPoint(center);
            if (!CameraMath.Finite(radius) || !CameraMath.Finite(half) || !CameraMath.Finite(center.x) ||
                !CameraMath.Finite(center.y) || !CameraMath.Finite(center.z) ||
                radius <= 0f || half <= 0f || axis.sqrMagnitude < 0.99f || aim.sqrMagnitude < 0.99f)
                return false;

            var segment = Mathf.Max(0f, half - radius * 1.05f);
            var offset = center - pivot;
            var parameter = LyraPrediction.AnchorParameter(Vector3.Dot(axis, aim), Vector3.Dot(offset, aim),
                Vector3.Dot(offset, axis), segment);
            anchor = center + axis * parameter;
            probeRadius = Mathf.Min(ContactSkin, radius * 0.25f);
            return body.bounds.Contains(anchor);
        }

        private PredictionState VerifyAnchor(Collider body, Vector3 anchor, float radius, Transform? player, Transform? target)
        {
            var bodyLayer = 1 << body.gameObject.layer;
            while (true)
            {
                var count = Physics.OverlapSphereNonAlloc(anchor, radius, _overlaps, Mask | bodyLayer, QueryTriggerInteraction.Ignore);
                if (count == _overlaps.Length)
                {
                    if (_overlaps.Length == MaximumQueryResults)
                        return PredictionState.AnchorQuerySaturated;
                    Array.Resize(ref _overlaps, _overlaps.Length * 2);
                    continue;
                }

                var confirmedBody = false;
                for (var index = 0; index < count; index++)
                {
                    var collider = _overlaps[index];
                    if (collider == body)
                        confirmedBody = true;
                    else if (collider != null && ((1 << collider.gameObject.layer) & Mask) != 0 &&
                        Classify(collider, player, target) == Blocker.Solid)
                        return PredictionState.AnchorObstructed;
                }
                return confirmedBody ? PredictionState.Active : PredictionState.AnchorBodyUnconfirmed;
            }
        }

        private FeelerStatus TraceFeeler(Vector3 origin, Vector3 direction, float length, Transform? player, Transform? target,
            out float distance, out Collider? blocker)
        {
            distance = length;
            blocker = null;
            var magnitude = direction.sqrMagnitude;
            if (!CameraMath.Finite(magnitude) || magnitude < 0.99f)
                return FeelerStatus.Unknown;

            int count;
            while (true)
            {
                count = Physics.RaycastNonAlloc(origin, direction, _hits, length, Mask, QueryTriggerInteraction.Ignore);
                if (count < _hits.Length)
                    break;
                if (_hits.Length == MaximumQueryResults)
                    return FeelerStatus.Unknown;
                Array.Resize(ref _hits, _hits.Length * 2);
            }

            var scan = new LyraPrediction.RayHits(length);
            for (var index = 0; index < count; index++)
            {
                var hit = _hits[index];
                scan.Observe(index, Classify(hit.collider, player, target) == Blocker.Solid,
                    hit.distance, Vector3.Dot(hit.normal, direction), ContactSkin);
            }
            if (scan.Status == FeelerStatus.Hit)
            {
                distance = scan.Distance;
                blocker = _hits[scan.Nearest].collider;
            }
            return scan.Status;
        }
    }

    internal enum PredictionState
    {
        Uninitialized, ScopeReset, Disabled, ConfigurationChanged, BodyChanged, Active, UnverifiedHard,
        MissingBody, InvalidBodyGeometry, AnchorObstructed, AnchorQuerySaturated, AnchorBodyUnconfirmed, InvalidRay
    }

#if LUMALENS_DEV
    internal readonly struct FeelerSample
    {
        internal readonly FeelerStatus Status;
        internal readonly int Countdown;
        internal readonly float Fraction;
        internal readonly Collider? Blocker;

        internal FeelerSample(FeelerStatus status, int countdown, float fraction, Collider? blocker)
        {
            (Status, Countdown, Fraction, Blocker) = (status, countdown, fraction, blocker);
        }
    }

    internal readonly struct PredictionReport
    {
        internal readonly PredictionState State;
        internal readonly PredictionState PreviousState;
        internal readonly Vector3 Anchor;
        internal readonly Collider? Body;
        internal readonly float Aggregate;
        internal readonly float Soft;
        internal readonly FeelerSample[]? Samples;

        internal PredictionReport(PredictionState state, PredictionState previous = default, Vector3 anchor = default,
            Collider? body = null, float aggregate = float.NaN, float soft = float.NaN, FeelerSample[]? samples = null)
        {
            (State, PreviousState, Anchor, Body, Aggregate, Soft, Samples) =
                (state, previous, anchor, body, aggregate, soft, samples);
        }
    }
#endif
}
