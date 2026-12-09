// Reference fixture adapted from Cinemachine 3.1.8, d4eb4f2b90295cdd615a49d5cbbc89f9f0fa46d5.
// Copyright (c) 2025 Unity Technologies ApS. See licenses/Unity-Cinemachine.txt.
using System;
using System.Numerics;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class CinemachineReferenceTests
    {
        [Theory]
        [InlineData(10f, 0.2f, 0.1f, 9f)]
        [InlineData(10f, 0.2f, 0.2f, 9.9f)]
        [InlineData(-10f, 0.2f, 0.1f, -9f)]
        [InlineData(10f, 0f, 0.016f, 10f)]
        [InlineData(10f, 0.2f, 0f, 0f)]
        [InlineData(0.00005f, 1f, 0f, 0.00005f)]
        public void StandardDampMatchesReference(float initial, float duration, float dt, float expected)
        {
            Assert.Equal(expected, CinemachineCollision.StandardDamp(initial, duration, dt), 5);
            var remaining = initial;
            for (var i = 0; i < 10; ++i)
                remaining -= CinemachineCollision.StandardDamp(remaining, duration, dt / 10f);
            Assert.InRange(Math.Abs(initial - remaining - expected), 0f, 0.0001f);
        }

        [Fact]
        public void DeoccluderPullForwardMatchesVectorReferenceAcrossZoomOrbitAndTimers()
        {
            const float minTime = 0.15f, hold = 0.4f, inward = 0.45f, outward = 0.25f;
            var input = new (float time, float dt, float distance, float hit, float heading)[]
            {
                (1.00f, -1f, 8, 4, 0), // invalid previous state applies immediately
                (1.10f, .10f, 8, 8, 15),
                (1.20f, .10f, 8, 6, 30), // restart the occlusion clock, reuse previous displacement
                (1.30f, .10f, 12, 12, 60), // brief occlusion clears; independently zoom out
                (1.40f, .10f, 12, 3, 80),
                (1.50f, .10f, 12, 3, 92),
                (1.60f, .10f, 12, 3, 97), // persistent occlusion starts inward damping
                (1.70f, .10f, 10, 3, 99), // independently zoom in
                (1.80f, .10f, 10, 10, 100),
                (2.20f, .40f, 10, 10, 107), // held distance expires; damping time changes
                (2.30f, .10f, 10, 10, 110),
                (2.40f, -1f, 10, 7, 170),
                (2.50f, 0f, 10, 10, 170)
            };

            var production = new CinemachineCollision.Deoccluder();
            var reference = new PullForwardReference();
            float previousHeading = 0f;
            foreach (var frame in input)
            {
                var radians = MathF.PI / 180f;
                var orbit = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, frame.heading * radians));
                var bypass = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (frame.heading - previousHeading) * radians);
                var expected = reference.Step(orbit * frame.distance, orbit * frame.hit, bypass, frame.time, frame.dt,
                    minTime, hold, inward, outward);
                var actual = production.Step(frame.distance, frame.hit, frame.time, frame.dt,
                    minTime, hold, inward, outward);
                Assert.InRange(Vector3.Distance(expected, orbit * actual), 0f, 0.0001f);
                Assert.Equal(reference.OcclusionStart, production.OcclusionStartTime, 5);
                Assert.Equal(reference.DampTime, production.PreviousDampTime, 5);
                previousHeading = frame.heading;
            }
        }

        [Fact]
        public void DecolliderMatchesReferenceDistanceHoldRecoveryAndZoomEstimate()
        {
            var stage = new CinemachineCollision.Decollider();
            // Cinemachine skips smoothing on invalid state and also on the first
            // clear frame after it: PreviousDistanceFromTarget was MaxValue.
            Assert.Equal(4f, stage.ApplySmoothingAndDamping(-4, 8, .5f, 1, -1, 0, .5f));
            Assert.Equal(8f, stage.ApplySmoothingAndDamping(0, 8, .5f, 1.1f, .1f, 0, .5f));
            Assert.Equal(4f, stage.ApplySmoothingAndDamping(-4, 8, .5f, 1.2f, .1f, .25f, .5f));
            Assert.Equal(4f, stage.ApplySmoothingAndDamping(0, 8, .5f, 1.3f, .1f, .25f, .5f));
            // At zoom 12, the previous offset estimates are 4 and 8. Pick 8.
            var expected = 12f - 4f * MathF.Pow(.01f, .1f / .5f);
            Assert.Equal(expected, stage.ApplySmoothingAndDamping(0, 12, .5f, 1.5f, .1f, .25f, .5f), 5);
            Assert.Equal(2f, stage.ApplySmoothingAndDamping(-10, 12, .5f, 1.6f, .1f, .25f, .5f));
            // The source deliberately skips smoothing when the correction is within CameraRadius.
            Assert.Equal(.25f, stage.ApplySmoothingAndDamping(-11.75f, 12, .5f, 1.7f, .1f, .25f, .5f));
        }

        private sealed class PullForwardReference
        {
            private const float Epsilon = .0001f;
            private Vector3 _previousDisplacement, _previousOffset;
            private float _smoothedDistance, _smoothedTime;
            private bool _valid;
            internal float DampTime, OcclusionStart;

            private static bool AlmostZero(Vector3 value) => value.LengthSquared() < Epsilon * Epsilon;

            internal Vector3 Step(Vector3 initial, Vector3 raw, Quaternion bypass, float now, float dt,
                float minimumTime, float smoothing, float inward, float outward)
            {
                if (dt < 0)
                    _valid = false;
                if (_valid)
                    _previousDisplacement = Vector3.Transform(_previousDisplacement, bypass);
                var displacement = raw - initial;
                if (minimumTime > Epsilon)
                {
                    if (AlmostZero(displacement))
                        OcclusionStart = 0;
                    else
                    {
                        if (OcclusionStart <= 0)
                            OcclusionStart = now;
                        if (_valid && now - OcclusionStart < minimumTime)
                            displacement = _previousDisplacement;
                    }
                }
                if (smoothing > Epsilon)
                {
                    if (!_valid)
                        Reset(now, 0);
                    var pos = initial + displacement;
                    var distance = pos.Length();
                    if (distance > Epsilon)
                    {
                        var dir = pos / distance;
                        if (!AlmostZero(displacement) && (!_valid || _smoothedDistance == 0 || distance < _smoothedDistance))
                        {
                            _smoothedDistance = distance;
                            _smoothedTime = now;
                        }
                        if (_smoothedTime != 0 && now - _smoothedTime < smoothing)
                            distance = Math.Min(distance, _smoothedDistance);
                        displacement += dir * distance - pos;
                    }
                }
                if (AlmostZero(displacement))
                    Reset(now, smoothing);
                var dampTime = inward;
                if (_valid && inward + outward > Epsilon)
                {
                    var dispMag = displacement.LengthSquared();
                    var previous = _previousDisplacement.LengthSquared();
                    if (Math.Abs(dispMag - previous) > Epsilon * Epsilon)
                    {
                        dampTime = dispMag > previous ? inward : outward;
                        if (dispMag < Epsilon && dampTime < DampTime)
                            dampTime = DampTime + Damp(dampTime - DampTime, dampTime, dt);

                        var offset = initial + displacement;
                        var distance = offset.Length();
                        var direction = offset / distance;
                        var previousA = _previousOffset.Length();
                        var previousB = initial.Length() - MathF.Sqrt(previous);
                        if (Math.Abs(distance - previousB) < Math.Abs(distance - previousA))
                            previousA = previousB;
                        distance = previousA + Damp(distance - previousA, dampTime, dt);
                        displacement = direction * distance - initial;
                    }
                }
                _previousDisplacement = displacement;
                _previousOffset = initial + displacement;
                DampTime = dampTime;
                _valid = true;
                return _previousOffset;
            }

            private void Reset(float now, float smoothing)
            {
                if (now - _smoothedTime >= smoothing)
                    _smoothedTime = _smoothedDistance = 0f;
            }

            private static float Damp(float amount, float time, float dt)
            {
                if (time < Epsilon || Math.Abs(amount) < Epsilon)
                    return amount;
                return dt < Epsilon ? 0f : amount * (1f - MathF.Exp(-4.605170186f * dt / time));
            }
        }
    }
}
