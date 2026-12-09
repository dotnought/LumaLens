using System;
using BepInEx.Logging;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed partial class CameraClearance
    {
        // More than a full walkable tile in a single update is a target warp.
        private const float TargetWarpDistance = 4f;
        private readonly CinemachinePlacement _cinemachine = new CinemachinePlacement();
        private Collider[] _candidates = new Collider[32];
        private ObstructionMode? _mode;
        private Transform? _cinemachinePlayer, _cinemachineTarget;
        private RenderedPose? _previousPose, _startOfFrame;
        private Vector3 _previousTargetPosition, _previousPivot;
        private int _cinemachineFrame = -1;
        private bool _reportedCinemachineFailure;

        private void ResetCinemachine()
        {
            _cinemachine.Reset();
            _cinemachineFrame = -1;
            _previousPose = _startOfFrame = null;
            _cinemachinePlayer = _cinemachineTarget = null;
        }

        internal float ResolveGameplay(Camera camera, Vector3 pivot, Vector3 backward, float desired,
            Transform? player, Transform? target, ObstructionMode mode, float dt, float now, int frame,
            float recovery, float inward, float occlusion, float smoothing, ManualLogSource log
#if LUMALENS_DEV
            , out ClearanceReport report
#endif
            )
        {
            if (_mode != mode)
            {
                Reset();
                _mode = mode;
            }
            if (mode != ObstructionMode.CinemachineStyle)
                return Resolve(camera, pivot, backward, desired, player, target, dt, recovery
#if LUMALENS_DEV
                    , out report
#endif
                    );

            var targetPosition = target != null ? target.position : player != null ? player.position : pivot;
            if (_cinemachinePlayer != player || _cinemachineTarget != target ||
                (_cinemachineFrame >= 0 &&
                    ((targetPosition - _previousTargetPosition).sqrMagnitude > TargetWarpDistance * TargetWarpDistance ||
                     (pivot - _previousPivot).sqrMagnitude > TargetWarpDistance * TargetWarpDistance)))
                ResetCinemachine();

            _cinemachinePlayer = player;
            _cinemachineTarget = target;
            if (frame != _cinemachineFrame)
            {
                _startOfFrame = frame == _cinemachineFrame + 1 ? _previousPose : null;
                _cinemachineFrame = frame;
            }
            _previousTargetPosition = targetPosition;
            _previousPivot = pivot;

            var lens = ReadLens(camera);
            var query = new CinemachineQuery(this, pivot, backward, lens, player, target, _startOfFrame);
            CinemachinePlacementResult result;
            try
            {
                if (!CameraMath.Finite(lens.Radius) || lens.Radius < ContactSkin || !CameraMath.Finite(now))
                    throw new InvalidOperationException("invalid live projection or clock");
                result = _cinemachine.Resolve(ref query, desired, lens.Radius, frame, now, dt,
                    occlusion, smoothing, inward, recovery);
            }
            catch (Exception error)
            {
                _cinemachine.Reset();
                if (!_reportedCinemachineFailure)
                {
                    _reportedCinemachineFailure = true;
                    log.LogWarning($"Cinemachine camera clearance failed. Using legacy physical fallback. {error.Message}");
                }
                result = CinemachinePlacement.RecoverFromFailure(ref query, desired);
            }

            if (result.Endpoint == OrbitPose.Clear)
                _previousPose = new RenderedPose(pivot + backward * result.Distance, lens);
            else
                _previousPose = null;
#if LUMALENS_DEV
            report = query.Report(desired, result);
#endif
            return result.Distance;
        }

        private readonly struct RenderedPose
        {
            internal readonly Vector3 Eye;
            internal readonly Lens Lens;

            internal RenderedPose(Vector3 eye, Lens lens)
            {
                Eye = eye;
                Lens = lens;
            }
        }

        private struct CinemachineQuery : ICinemachinePlacementQueries
        {
            private readonly CameraClearance _owner;
            private readonly Vector3 _pivot, _backward;
            private readonly Lens _lens;
            private readonly RenderedPose? _start;
            private OrbitQuery _query;
#if LUMALENS_DEV
            private RaycastHit _visibilityHit;
            private Collider? _physicalCollider, _endpointCollider;
            private int _poseChecks;
#endif

            internal CinemachineQuery(CameraClearance owner, Vector3 pivot, Vector3 backward,
                Lens lens, Transform? player, Transform? target, RenderedPose? start) : this()
            {
                _owner = owner;
                _pivot = pivot;
                _backward = backward;
                _lens = lens;
                _start = start;
                _query = new OrbitQuery(owner, pivot, backward, lens.Rotation * lens.Center,
                    lens.Extent, lens.Rotation, player, target);
            }

            public OrbitPose FocusRay(float start, float length, out float distance, out float normalAlongOrbit)
            {
                var reach = _query.Cast(_pivot + _backward * start, 0f, length, OrbitQuery.QueryKind.Visibility,
                    _backward, _lens.Extent, _lens.Rotation, out var hit, rawHit: true);
                distance = hit.distance;
                normalAlongOrbit = Vector3.Dot(hit.normal, _backward);
#if LUMALENS_DEV
                _visibilityHit = hit;
#endif
                if (float.IsNaN(reach))
                    return OrbitPose.Unknown;
                return hit.collider == null ? OrbitPose.Clear : OrbitPose.Occupied;
            }

            public int CollectCandidates(float distance, float radius, out bool uncertain)
            {
                var eye = _pivot + _backward * distance;
                while (true)
                {
                    var hits = _owner._candidates;
                    var count = Physics.OverlapCapsuleNonAlloc(_pivot, eye, radius, hits,
                        _owner.Mask, QueryTriggerInteraction.Ignore);
                    if (count < hits.Length)
                    {
                        var accepted = 0;
                        for (var i = 0; i < count; ++i)
                            if (_query.Solid(hits[i]))
                                hits[accepted++] = hits[i];
                        uncertain = false;
                        return accepted;
                    }
                    if (hits.Length == MaximumQueryResults)
                    {
                        uncertain = true;
                        return count;
                    }
                    Array.Resize(ref _owner._candidates, hits.Length * 2);
                }
            }

            public bool CandidateRay(int index, float length, out float distance)
            {
                var found = _owner._candidates[index].Raycast(new Ray(_pivot, _backward), out var hit, length);
                distance = hit.distance;
                return found;
            }

            public OrbitPose CandidatePose(int index, float distance)
            {
                var collider = _owner._candidates[index];
                var pose = Pose(distance, collider, out _);
#if LUMALENS_DEV
                if (pose == OrbitPose.Occupied)
                    _physicalCollider = collider;
#endif
                return pose;
            }

            public OrbitPose Endpoint(float distance)
            {
                var pose = Pose(distance, null, out var blocker);
#if LUMALENS_DEV
                ++_poseChecks;
                if (blocker != null)
                    _endpointCollider = blocker;
#endif
                return pose;
            }

            private OrbitPose Pose(float distance, Collider? only, out Collider? blocker)
            {
                var eye = _pivot + _backward * distance;
                var a = _query.Overlap(eye, false, out var eyeBlocker, only);
                var b = _query.Overlap(eye + _query.NearOffset, true, out var planeBlocker, only);
                blocker = eyeBlocker ?? planeBlocker;
                if (a == OrbitPose.Occupied || b == OrbitPose.Occupied)
                    return OrbitPose.Occupied;
                return a == OrbitPose.Unknown || b == OrbitPose.Unknown ? OrbitPose.Unknown : OrbitPose.Clear;
            }

            public bool TryLegacy(float requested, out float distance)
            {
                var visibility = _query.Visibility(requested);
                var result = OrbitClearance.Solve(ref _query, Mathf.Min(_lens.Center.z, requested), requested, visibility);
                distance = result.Distance;
                // Even the legacy solver's ambiguous results can supply a candidate.
                // The placement pipeline independently certifies its endpoint and path.
                return CameraMath.Finite(distance) && distance > 0f && distance <= requested;
            }

            public MovementClearance Movement(float distance)
            {
                if (!(_start is RenderedPose start))
                    return MovementClearance.NoPreviousPose;

                var eye = _pivot + _backward * distance;
                var travel = eye - start.Eye;
                var length = travel.magnitude;
                var angle = AngularDistance(start.Lens.Rotation, _lens.Rotation);
                if (!CameraMath.Finite(length) || !CameraMath.Finite(angle))
                    return MovementClearance.Uncertain;
                var direction = length > 0f ? travel / length : _backward;

                var eyeStart = _query.Overlap(start.Eye, false, out _);
                if (eyeStart != OrbitPose.Clear)
                    return MovementClearance.Uncertain; // Geometry can enter the previously clear camera.
                var eyeReach = _query.Cast(start.Eye, 0f, length, OrbitQuery.QueryKind.Eye, direction,
                    _lens.Extent, _lens.Rotation, out var eyeHit, rawHit: true);
                if (float.IsNaN(eyeReach))
                    return MovementClearance.Uncertain;
                if (eyeHit.collider != null)
                    return MovementClearance.Blocked;

                // Enclose the current and previous lenses, then cover rotation through each
                // segment with the maximum chord displacement from its midpoint orientation.
                var low = Vector3.Min(start.Lens.Center - start.Lens.Extent, _lens.Center - _lens.Extent);
                var high = Vector3.Max(start.Lens.Center + start.Lens.Extent, _lens.Center + _lens.Extent);
                var center = (high + low) * 0.5f;
                var extent = (high - low) * 0.5f;
                var radius = Vector3.Max(new Vector3(-low.x, -low.y, -low.z), high).magnitude;
                var pieces = Mathf.Max(1, Mathf.CeilToInt(angle / 8f));
                var padding = 2f * radius * Mathf.Sin(angle * Mathf.Deg2Rad / (4f * pieces));
                var expanded = extent + Vector3.one * padding;
                var approximate = angle > 0f || !start.Lens.Center.Equals(_lens.Center) || !start.Lens.Extent.Equals(_lens.Extent);
                for (var i = 0; i < pieces; ++i)
                {
                    var orientation = Quaternion.Slerp(start.Lens.Rotation, _lens.Rotation, (i + 0.5f) / pieces);
                    var origin = start.Eye + travel * ((float)i / pieces) + orientation * center;
                    var initial = _query.Overlap(origin, true, expanded, orientation, out _);
                    if (initial != OrbitPose.Clear)
                        return MovementClearance.Uncertain;
                    var reach = _query.Cast(origin, 0f, length / pieces, OrbitQuery.QueryKind.NearPlane,
                        direction, expanded, orientation, out var hit, rawHit: true);
                    if (float.IsNaN(reach))
                        return MovementClearance.Uncertain;
                    if (hit.collider != null)
                        return approximate ? MovementClearance.Uncertain : MovementClearance.Blocked;
                }
                return MovementClearance.Clear;
            }

            private static float AngularDistance(Quaternion from, Quaternion to)
            {
                // Unity's Quaternion.Angle rounds sufficiently small rotations to zero.
                // The short quaternion chord retains the small changes needed by the envelope.
                var sign = Quaternion.Dot(from, to) < 0f ? -1f : 1f;
                var vector = new Vector3(from.x - sign * to.x, from.y - sign * to.y, from.z - sign * to.z);
                var w = from.w - sign * to.w;
                var chord = Mathf.Sqrt(vector.sqrMagnitude + w * w);
                return 4f * Mathf.Asin(Mathf.Clamp01(chord * 0.5f)) * Mathf.Rad2Deg;
            }

#if LUMALENS_DEV
            internal ClearanceReport Report(float desired, CinemachinePlacementResult result)
            {
                var hit = _visibilityHit;
                return new ClearanceReport(_owner.Mask, desired, result, _lens.Center.z,
                    _pivot + _backward * result.VisualDistance, _query.NearOffset, _lens.Extent,
                    _lens.Rotation, hit, _physicalCollider, _endpointCollider, _poseChecks, _query.Ignored, _query.IgnoredCollider);
            }
#endif
        }
    }
}
