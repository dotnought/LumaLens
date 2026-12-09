using System;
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
        private Transform? _cinemachinePlayer, _cinemachineTarget;
        private Vector3 _previousTargetPosition, _previousPivot;
        private bool _hasCinemachineTarget;

        private void ResetCinemachine()
        {
            _cinemachine.Reset();
            _hasCinemachineTarget = false;
            _cinemachinePlayer = _cinemachineTarget = null;
        }

        private float ResolveCinemachine(Camera camera, Vector3 pivot, Vector3 backward, float desired,
            Transform? player, Transform? target, float dt, float now, int frame,
            float recovery, float inward, float occlusion, float smoothing
#if LUMALENS_DEV
            , out ClearanceReport report
#endif
            )
        {
            var targetPosition = target != null ? target.position : player != null ? player.position : pivot;
            if (_cinemachinePlayer != player || _cinemachineTarget != target ||
                (_hasCinemachineTarget &&
                    ((targetPosition - _previousTargetPosition).sqrMagnitude > TargetWarpDistance * TargetWarpDistance ||
                     (pivot - _previousPivot).sqrMagnitude > TargetWarpDistance * TargetWarpDistance)))
                ResetCinemachine();

            _cinemachinePlayer = player;
            _cinemachineTarget = target;
            _hasCinemachineTarget = true;
            _previousTargetPosition = targetPosition;
            _previousPivot = pivot;

            var lens = ReadLens(camera);
            var radius = lens.Radius;
            if (!CameraMath.Finite(radius) || radius < ContactSkin || !CameraMath.Finite(now))
                throw new InvalidOperationException("Invalid live projection or clock.");

            var query = new CinemachineQuery(this, pivot, backward, lens, player, target);
            var result = _cinemachine.Resolve(ref query, desired, radius, frame, now, dt,
                occlusion, smoothing, inward, recovery);
            if (!CameraMath.Finite(result.Distance))
                throw new InvalidOperationException("Cinemachine returned a non-finite distance.");
#if LUMALENS_DEV
            report = query.Report(desired, result);
#endif
            return result.Distance;
        }

        private struct CinemachineQuery : ICinemachineQueries
        {
            private readonly CameraClearance _owner;
            private readonly Vector3 _pivot, _backward;
            private readonly Lens _lens;
            private OrbitQuery _query;
#if LUMALENS_DEV
            private RaycastHit _visibilityHit;
            private Collider? _physicalCollider;
#endif

            internal CinemachineQuery(CameraClearance owner, Vector3 pivot, Vector3 backward,
                Lens lens, Transform? player, Transform? target) : this()
            {
                _owner = owner;
                _pivot = pivot;
                _backward = backward;
                _lens = lens;
                _query = new OrbitQuery(owner, pivot, backward, lens.Rotation * lens.Center,
                    lens.Extent, lens.Rotation, player, target);
            }

            public OrbitPose FocusRay(float start, float length, out float distance, out float normalAlongOrbit)
            {
                var reach = _query.Cast(_pivot + _backward * start, 0f, length, OrbitQuery.QueryKind.Visibility,
                    out var hit, rawHit: true);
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

#if LUMALENS_DEV
            internal ClearanceReport Report(float desired, CinemachinePlacementResult result)
            {
                var endpoint = OrbitPose.Unknown;
                Collider? endpointCollider = null;
                try
                {
                    endpoint = Pose(result.Distance, null, out endpointCollider);
                }
                catch (Exception)
                {
                    // A diagnostic query failure cannot change the applied distance.
                }

                return new ClearanceReport(_owner.Mask, desired, result, _lens.Center.z,
                    _pivot + _backward * result.Distance, _query.NearOffset, _lens.Extent,
                    _lens.Rotation, _visibilityHit, _physicalCollider, endpoint, endpointCollider,
                    _query.Ignored, _query.IgnoredCollider);
            }
#endif
        }
    }
}
