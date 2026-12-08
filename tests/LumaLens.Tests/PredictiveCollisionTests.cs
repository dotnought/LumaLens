using System;
using System.Collections.Generic;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class PredictiveCollisionTests
    {
        [Fact]
        public void SourceChannelsHaveTheSpecifiedOrderWeightsAndCadence()
        {
            var expected = new[]
            {
                (0, 0, 1f, 0), (0, 16, 0.75f, 3), (0, -16, 0.75f, 3), (0, 32, 0.5f, 5),
                (0, -32, 0.5f, 5), (20, 0, 1f, 4), (-20, 0, 0.5f, 4)
            };
            Assert.Equal(expected.Length, LyraPrediction.ChannelCount);
            var state = new LyraPrediction();
            for (var index = 0; index < expected.Length; index++)
            {
                var (pitch, yaw, weight, interval) = expected[index];
                var channel = LyraPrediction.Channel(index);
                Assert.Equal((pitch, yaw, weight, weight, interval),
                    (channel.Pitch, channel.Yaw, channel.WorldWeight, channel.PawnWeight, channel.Interval));
                var actual = new List<int>();
                var cadence = interval + 1;
                for (var frame = 0; frame <= cadence * 2; frame++)
                    if (state.TraceDue(index))
                        actual.Add(frame);
                Assert.Equal(new[] { 0, cadence, cadence * 2 }, actual);
            }
        }

        [Fact]
        public void AcceptedHitTracesNextFrameAndDuplicatesOnlyReapplyHardBound()
        {
            var state = new LyraPrediction();
            Assert.True(state.BeginFrame(10));
            Assert.True(state.TraceDue(1));
            state.AcceptHit(1);
            Assert.Equal(0, state.Countdown(1));
            Assert.True(state.TraceDue(2));
            Assert.False(state.BeginFrame(10));
            Assert.Equal(3, state.Countdown(2));
            Near(8f, state.Apply(0.8f, 10f, 10f, 0.4f));
            Near(3f, state.Apply(state.AppliedFraction, 10f, 3f, 0.4f));
            Assert.False(state.BeginFrame(10));
            Assert.True(state.BeginFrame(11));
            Assert.True(state.TraceDue(1));
            Assert.False(state.TraceDue(2));
            state.Reset();
            Assert.True(float.IsNaN(state.AppliedFraction));
            Assert.False(state.BeginFrame(11));
            Assert.True(state.BeginFrame(12));
            Assert.True(state.TraceDue(2));
            state.Invalidate(13);
            Assert.False(state.BeginFrame(13));
            Assert.True(state.BeginFrame(14));
            Assert.True(state.TraceDue(2));
        }

        [Fact]
        public void HitDistanceOverwritesWeightsAndInwardBlendIsLinear()
        {
            var frame = new LyraPrediction.Frame(1f, 1f);
            foreach (var channel in new[] { 1, 3, 5 })
            {
                var candidate = LyraPrediction.HitFraction(4.006f, 10f, 0.006f);
                Assert.True(LyraPrediction.Channel(channel).WorldWeight > 0f);
                Near(0.4f, candidate);
                frame.Observe(candidate);
            }

            Near(0.88f, frame.Blend(0.02f, 0.10f, 0.15f));
            var next = new LyraPrediction.Frame(0.88f, 1f);
            next.Observe(frame.Aggregate);
            Near(0.784f, next.Blend(0.02f, 0.10f, 0.15f));
            Near(0.4f, next.Blend(0.02f, 0f, 0.15f));
            Near(0.4f, next.Blend(0.02f, 0.10f, 0.15f, reset: true));
        }

        [Fact]
        public void HardContactClampsAndOutwardRecoveryDoesNotReuseSkippedHits()
        {
            var blocked = new LyraPrediction.Frame(0.88f, 0.3f);
            blocked.Observe(0.2f);
            Near(0.3f, blocked.Blend(0.02f, 0.10f, 0.15f));

            var skipped = new LyraPrediction.Frame(0.4f, 1f);
            Near(1f, skipped.Aggregate);
            Near(0.4f, skipped.Soft);
            Near(0.48f, skipped.Blend(0.02f, 0.10f, 0.15f));
            Near(1f, skipped.Blend(0.02f, 0.10f, 0f));
            Near(0.4f, skipped.Blend(-0.02f, 0.10f, 0.15f));
            skipped.Observe(1f); // A missed, ignored, or unknown ray executes with no hit.
            Near(1f, skipped.Soft);
            Near(0.48f, skipped.Blend(0.02f, 0.10f, 0.15f));
        }

        [Fact]
        public void GroundOverlapCanNeitherUndercutTheClearStartNorSupplyAnAmbiguousHardBound()
        {
            var state = new LyraPrediction();
            Near(3f, state.Apply(0.1f, 10f, 8f, 3f));
            Near(0.3f, state.AppliedFraction);
            Near(8f, state.Apply(1f, 10f, 8f, 3f));
            foreach (var failure in new[] { OrbitLimit.NoClearPose, OrbitLimit.PoseQuerySaturated, OrbitLimit.SweepQuerySaturated })
                Assert.False(LyraPrediction.Certified(new OrbitClearanceResult(8f, 3f, failure), 10f, false));

            Assert.False(LyraPrediction.Certified(new OrbitClearanceResult(8f, 3f, OrbitLimit.Clear), 10f, true));
            Assert.False(LyraPrediction.Certified(new OrbitClearanceResult(2f, 3f, OrbitLimit.Clear), 10f, false));
            Assert.True(LyraPrediction.Certified(new OrbitClearanceResult(8f, 3f, OrbitLimit.SweptContact), 10f, false));
        }

        [Fact]
        public void RollFreeBasisUsesLyraSignsAndPreservesLength()
        {
            Assert.True(LyraPrediction.Channel(1).Right > 0f);
            Assert.True(LyraPrediction.Channel(2).Right < 0f);
            Assert.True(LyraPrediction.Channel(5).Up < 0f);
            Assert.True(LyraPrediction.Channel(6).Up > 0f);
            for (var i = 0; i < LyraPrediction.ChannelCount; i++)
            {
                var ray = LyraPrediction.Channel(i);
                Near(1f, ray.Forward * ray.Forward + ray.Right * ray.Right + ray.Up * ray.Up);
            }
        }

        [Fact]
        public void InteriorAnchorClampsNearCapsAndHandlesParallelAim()
        {
            Near(-0.45f, LyraPrediction.AnchorParameter(0f, 0f, 0.8f, 0.45f));
            Near(-0.3f, LyraPrediction.AnchorParameter(0f, 0f, 0.3f, 0.45f));
            Near(-0.45f, LyraPrediction.AnchorParameter(1f, 0.8f, 0.8f, 0.45f));
            Near(0f, LyraPrediction.AnchorParameter(0f, 0.8f, -0.3f, 0f));
        }

        [Fact]
        public void UnorderedRayHitsSelectTheNearestSolidAndRejectUncertainOriginHits()
        {
            var scan = new LyraPrediction.RayHits(10f);
            scan.Observe(0, false, 1f, -1f, 0.006f);
            Assert.Equal(FeelerStatus.Ignored, scan.Status);
            scan.Observe(1, true, 7f, -1f, 0.006f);
            scan.Observe(2, true, 4f, -1f, 0.006f);
            scan.Observe(3, true, 0.003f, 1f, 0.006f);
            scan.Observe(4, true, 6f, -1f, 0.006f);
            Assert.Equal(FeelerStatus.Hit, scan.Status);
            Assert.Equal(2, scan.Nearest);
            Near(4f, scan.Distance);
            scan.Observe(5, true, 0f, 1f, 0.006f);
            Assert.Equal(FeelerStatus.Unknown, scan.Status);
        }

        [Theory]
        [InlineData(5f, 3f, 1f, false)]
        [InlineData(5f, 9.21f, 1f, true)]
        [InlineData(20f, 9.21f, 0f, false)]
        [InlineData(42f, 9.21f, 0f, false)]
        [InlineData(82f, 9.21f, 0f, false)]
        public void ModeledLevelFloorOnlyAffectsAFeelerWhenItsRayActuallyReachesIt(float pitch, float distance, float focusHeight, bool hitsFloor)
        {
            // Roll-free frame over a level floor. Use a conservative low interior
            // capsule anchor and representative adaptive focus heights.
            const float anchorHeight = 0.55f;
            var radians = pitch * Math.PI / 180d;
            var vertical = focusHeight + distance * Math.Sin(radians) - anchorHeight;
            var horizontal = distance * Math.Cos(radians);
            var aimPitch = Math.Atan2(vertical, horizontal);
            var down = LyraPrediction.Channel(5);
            var directionY = down.Forward * Math.Sin(aimPitch) + down.Up * Math.Cos(aimPitch);
            var length = Math.Sqrt(vertical * vertical + horizontal * horizontal);
            Assert.Equal(hitsFloor, directionY < 0d && -anchorHeight / directionY < length);
        }

        private static void Near(float expected, float actual) =>
            Assert.InRange(actual, expected - 1e-5f, expected + 1e-5f);
    }
}
