// Portions adapted from Cinemachine 3.1.8, commit d4eb4f2b90295cdd615a49d5cbbc89f9f0fa46d5.
// Copyright (c) 2025 Unity Technologies ApS. See licenses/Unity-Cinemachine.txt.
// Original methods: StandardDamp, PullCameraInFrontOfNearestObstacle, the PullCameraForward
// Body stage and its VcamExtraState, DecollideCamera, and ApplySmoothingAndDamping.
using System;
using System.Collections.Generic;

namespace LumaLens.Core
{
    internal enum ObstructionMode { CinemachineStyle, Legacy }

    internal static class CinemachineCollision
    {
        internal const float Epsilon = 0.0001f;
        private const float PrecisionSlush = 0.001f;
        internal const float MinimumCastDistance = 0.3f + PrecisionSlush;
        private const float LogNegligibleResidual = -4.605170186f;

        internal static float StandardDamp(float initial, float dampTime, float deltaTime)
        {
            if (dampTime < Epsilon || Math.Abs(initial) < Epsilon)
                return initial;
            if (deltaTime < Epsilon)
                return 0f;
            return initial * (1f - (float)Math.Exp(LogNegligibleResidual * deltaTime / dampTime));
        }

        internal static float PullCameraInFrontOfNearestObstacle<T>(ref T query, float targetDistance, out bool uncertain)
            where T : struct, ICinemachineQueries
        {
            uncertain = false;
            // Reference zero-radius branch. Project the precision-slush push along the orbit.
            var minDistance = MinimumCastDistance;
            if (targetDistance <= minDistance)
                return targetDistance;
            var length = Math.Max(targetDistance - minDistance, PrecisionSlush);
            var result = query.FocusRay(minDistance, length, out var hitDistance, out var normalAlongOrbit);
            uncertain = result == OrbitPose.Unknown;
            return result == OrbitPose.Occupied
                ? Math.Max(minDistance, minDistance + hitDistance + normalAlongOrbit * PrecisionSlush)
                : targetDistance;
        }

        // The reference computes vector offsets. Both displacements are constrained to the
        // native orbit, so their signed components transport with the orbit's rotation.
        internal struct Deoccluder
        {
            internal float PreviousDisplacement { get; private set; }
            internal float OcclusionStartTime { get; private set; }
            internal float PreviousDampTime { get; private set; }
            internal bool StateIsValid { get; private set; }

            private float _previousCameraOffset;
            private float _smoothedDistance;
            private float _smoothedTime;

            internal float Step(float initial, float target, float now, float deltaTime,
                float minimumOcclusionTime, float smoothingTime, float dampingWhenOccluded, float damping)
            {
                if (deltaTime < 0f)
                    StateIsValid = false;

                var displacement = target - initial;
                if (minimumOcclusionTime > Epsilon)
                {
                    if (Math.Abs(displacement) < Epsilon)
                        OcclusionStartTime = 0f;
                    else
                    {
                        if (OcclusionStartTime <= 0f)
                            OcclusionStartTime = now;
                        if (StateIsValid && now - OcclusionStartTime < minimumOcclusionTime)
                            displacement = PreviousDisplacement;
                    }
                }

                if (smoothingTime > Epsilon)
                {
                    if (!StateIsValid)
                        ResetDistanceSmoothing(now, 0f);

                    var pos = initial + displacement;
                    var distance = Math.Abs(pos);
                    if (distance > Epsilon)
                    {
                        if (Math.Abs(displacement) >= Epsilon)
                            UpdateDistanceSmoothing(distance, now);
                        distance = ApplyDistanceSmoothing(distance, now, smoothingTime);
                        displacement += Math.Sign(pos) * distance - pos;
                    }
                }

                if (Math.Abs(displacement) < Epsilon)
                    ResetDistanceSmoothing(now, smoothingTime);

                var dampTime = dampingWhenOccluded;
                if (StateIsValid && dampingWhenOccluded + damping > Epsilon)
                {
                    var dispMag = displacement * displacement;
                    var prevDispMag = PreviousDisplacement * PreviousDisplacement;
                    if (Math.Abs(dispMag - prevDispMag) > Epsilon * Epsilon)
                    {
                        dampTime = dispMag > prevDispMag ? dampingWhenOccluded : damping;
                        if (dispMag < Epsilon && dampTime < PreviousDampTime)
                            dampTime = PreviousDampTime + StandardDamp(dampTime - PreviousDampTime, dampTime, deltaTime);

                        var newOffset = initial + displacement;
                        var newOffsetMag = Math.Abs(newOffset);
                        var newOffsetDir = Math.Sign(newOffset);
                        var prevOffsetMag = Math.Abs(_previousCameraOffset);
                        var prevOffsetMag2 = initial - (float)Math.Sqrt(prevDispMag);
                        if (Math.Abs(newOffsetMag - prevOffsetMag2) < Math.Abs(newOffsetMag - prevOffsetMag))
                            prevOffsetMag = prevOffsetMag2;

                        newOffsetMag = prevOffsetMag + StandardDamp(newOffsetMag - prevOffsetMag, dampTime, deltaTime);
                        displacement = newOffsetDir * newOffsetMag - initial;
                    }
                }

                PreviousDisplacement = displacement;
                _previousCameraOffset = initial + displacement;
                PreviousDampTime = dampTime;
                StateIsValid = true;
                return _previousCameraOffset;
            }

            private float ApplyDistanceSmoothing(float distance, float now, float smoothingTime)
            {
                if (_smoothedTime != 0f && smoothingTime > Epsilon && now - _smoothedTime < smoothingTime)
                    return Math.Min(distance, _smoothedDistance);
                return distance;
            }

            private void UpdateDistanceSmoothing(float distance, float now)
            {
                if (!StateIsValid || _smoothedDistance == 0f || distance < _smoothedDistance)
                {
                    _smoothedDistance = distance;
                    _smoothedTime = now;
                }
            }

            private void ResetDistanceSmoothing(float now, float smoothingTime)
            {
                if (now - _smoothedTime >= smoothingTime)
                    _smoothedDistance = _smoothedTime = 0f;
            }
        }

        internal struct Decollider
        {
            internal float PreviousDecollisionDisplacement { get; private set; }
            private float _previousDistanceFromTarget;
            private float _smoothedDistance;
            private float _smoothingStartTime;

            internal float ApplySmoothingAndDamping(float displacement, float oldCamPos, float radius,
                float now, float deltaTime, float smoothingTime, float damping)
            {
                var newOffset = oldCamPos + displacement;
                var newOffsetMag = float.MaxValue;
                if (deltaTime >= 0f)
                {
                    newOffsetMag = Math.Abs(newOffset);
                    if (newOffsetMag > radius)
                    {
                        var newOffsetDir = Math.Sign(newOffset);
                        if (smoothingTime > Epsilon)
                        {
                            newOffsetMag = UpdateDistanceSmoothing(newOffsetMag, smoothingTime,
                                Math.Abs(displacement) >= Epsilon, now);
                            displacement = newOffsetDir * newOffsetMag - oldCamPos;
                        }
                        if (damping > Epsilon && newOffsetMag > _previousDistanceFromTarget)
                        {
                            var prevOffsetMag = _previousDistanceFromTarget;
                            var prevOffsetMag2 = oldCamPos - Math.Abs(PreviousDecollisionDisplacement);
                            if (Math.Abs(newOffsetMag - prevOffsetMag2) < Math.Abs(newOffsetMag - prevOffsetMag))
                                prevOffsetMag = prevOffsetMag2;

                            newOffsetMag = prevOffsetMag + StandardDamp(newOffsetMag - prevOffsetMag, damping, deltaTime);
                            displacement = newOffsetDir * newOffsetMag - oldCamPos;
                        }
                    }
                }
                _previousDistanceFromTarget = newOffsetMag;
                PreviousDecollisionDisplacement = displacement;
                return oldCamPos + displacement;
            }

            private float UpdateDistanceSmoothing(float distance, float smoothingTime, bool haveDisplacement, float now)
            {
                if (haveDisplacement && (_smoothedDistance == 0f || distance <= _smoothedDistance))
                {
                    _smoothedDistance = distance;
                    _smoothingStartTime = now;
                }
                if (_smoothingStartTime != 0f && now - _smoothingStartTime < smoothingTime)
                    distance = Math.Min(distance, _smoothedDistance);

                if (!haveDisplacement && now - _smoothingStartTime >= smoothingTime)
                    _smoothedDistance = _smoothingStartTime = 0f;

                return distance;
            }
        }

        internal sealed class CandidateOrder
        {
            private static readonly IComparer<float> FarthestFirst = Comparer<float>.Create((a, b) => b.CompareTo(a));
            private float[] _distances = new float[32];
            private int[] _indices = new int[32];

            internal float DecollideCamera<T>(ref T query, float cameraDistance, float radius,
                out int count, out bool uncertain, out bool overlap) where T : struct, ICinemachineQueries
            {
                count = 0;
                uncertain = overlap = false;
                if (cameraDistance < Epsilon)
                    return cameraDistance;
                count = query.CollectCandidates(cameraDistance, radius - Epsilon, out uncertain);
                if (uncertain || count == 0)
                    return cameraDistance;

                if (_indices.Length < count)
                {
                    Array.Resize(ref _distances, count);
                    Array.Resize(ref _indices, count);
                }

                for (var i = 0; i < count; ++i)
                {
                    _indices[i] = i;
                    _distances[i] = 0f;
                    if (query.CandidateRay(i, cameraDistance + radius, out var hitDistance))
                    {
                        var distance = hitDistance - radius;
                        if (distance < radius)
                            distance = Math.Max(0.01f, distance + (radius - distance) * 0.5f);
                        _distances[i] = distance;
                    }
                }
                Array.Sort(_distances, _indices, 0, count, FarthestFirst);

                var newCamPos = cameraDistance;
                for (var i = 0; i < count; ++i)
                {
                    // A ray-miss candidate has no reference resolution distance. The real
                    // endpoint check below the pipeline handles any off-axis intersection.
                    if (_distances[i] == 0f)
                        continue;
                    var pose = query.CandidatePose(_indices[i], newCamPos);
                    uncertain |= pose == OrbitPose.Unknown;
                    if (pose == OrbitPose.Occupied)
                    {
                        overlap = true;
                        newCamPos = _distances[i];
                    }
                }
                return newCamPos;
            }
        }
    }

    internal interface ICinemachineQueries
    {
        OrbitPose FocusRay(float start, float length, out float distance, out float normalAlongOrbit);
        int CollectCandidates(float distance, float radius, out bool uncertain);
        bool CandidateRay(int index, float length, out float distance);
        OrbitPose CandidatePose(int index, float distance);
    }
}
