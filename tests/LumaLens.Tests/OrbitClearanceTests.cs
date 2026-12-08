using System;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class OrbitClearanceTests
    {
        [Fact]
        public void RecordedPivotPerturbationDoesNotCollapseTheOrbit()
        {
            const float desired = 9.211271f;
            const float recordedGround = 3.30f;
            foreach (var pivot in new[] { 3.30064154f, 3.30968857f })
            {
                var query = Ground(pivot - recordedGround, 42f, 0.124264091f);
                Assert.Equal(OrbitPose.Occupied, query.Pose(0.3f));
                var result = OrbitClearance.Solve(ref query, 0.3f, desired, desired);
                Assert.Equal(OrbitLimit.Clear, result.Limit);
                Assert.Equal(desired, result.Distance);
                Assert.InRange(result.ClearStart, 0.3f, 0.50f);
            }
        }

        [Fact]
        public void GroundAtTheFocusAllowsContinuousPitchAcrossTheEntireRange()
        {
            const float desired = 7.67815256f;
            for (var pitch = 5f; pitch <= 82f; pitch += 0.25f)
            {
                var query = Ground(0f, pitch, 0.124264091f);
                var result = OrbitClearance.Solve(ref query, 0.3f, desired, desired);
                Assert.Equal(OrbitLimit.Clear, result.Limit);
                Assert.Equal(desired, result.Distance);
                Assert.True(result.ClearStart > 0.3f);
            }
        }

        [Theory]
        [InlineData(1.8f, 1.83f)] // A thin intervening surface even with a clear destination.
        [InlineData(4.6f, 9.0f)] // The endpoint itself is occupied.
        public void SweepsAfterAnInitialCornerOverlapStillRespectSlabOnlyObstructions(float entry, float exit)
        {
            var query = Ground(0f, 42f, 0.124264091f);
            // The same concave mesh can contribute the floor and a disconnected roof/lip.
            // The center ray misses the lip, but continuous contact with the slab does not.
            query.Entry = entry;
            query.Exit = exit;
            var result = OrbitClearance.Solve(ref query, 0.3f, 7f, 7f);
            Assert.Equal(OrbitLimit.SweptContact, result.Limit);
            Assert.InRange(result.Distance, entry - 0.007f, entry - 0.005f);
            Assert.InRange(query.SweptFrom, 0.3f, entry);
        }

        [Fact]
        public void VisibilityBoundsTheOrbitEvenWhenTheCameraShapeFitsBeyondTheWall()
        {
            var query = Ground(0f, 42f, 0.124264091f);
            var result = OrbitClearance.Solve(ref query, 0.3f, 8f, 2.6f);
            Assert.Equal(OrbitLimit.Visibility, result.Limit);
            Assert.Equal(2.6f, result.Distance);
        }

        [Fact]
        public void AMissingClearPoseDoesNotInventAContactAtTheFocus()
        {
            var query = new SurfaceQuery { FloorUntil = 12f };
            var result = OrbitClearance.Solve(ref query, 0.3f, 8f, 8f);
            Assert.Equal(OrbitLimit.NoClearPose, result.Limit);
            Assert.Equal(8f, result.Distance);
            Assert.True(float.IsNaN(result.ClearStart));
            Assert.Equal(0f, query.SweptFrom);
        }

        private static SurfaceQuery Ground(float focusHeight, float pitch, float halfHeight)
        {
            // Flat floor model using the lens depth and rectangle from the sessions.
            // The slab center begins on or above the floor while its bottom edge
            // overlaps. This model exercises solver decisions, without Unity physics.
            var angle = pitch * MathF.PI / 180f;
            var rise = MathF.Sin(angle);
            var support = halfHeight * MathF.Cos(angle) + 0.006f * rise;
            return new SurfaceQuery { FloorUntil = 0.3f + (support - focusHeight) / rise };
        }

        private struct SurfaceQuery : IOrbitCollision
        {
            internal float FloorUntil;
            internal float Entry;
            internal float Exit;
            internal float SweptFrom;

            public OrbitPose Pose(float distance) =>
                distance <= FloorUntil || (distance >= Entry && distance <= Exit)
                    ? OrbitPose.Occupied
                    : OrbitPose.Clear;

            public float Sweep(float start, float end)
            {
                Assert.Equal(OrbitPose.Clear, Pose(start));
                SweptFrom = start;
                return Entry > start && Entry <= end ? Entry - 0.006f : end;
            }
        }
    }
}
