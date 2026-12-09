using System;
using System.Collections.Generic;
using System.Numerics;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class CinemachinePlacementTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void RecordedDecorativeContactsDoNotPullAClearCameraIn(bool lamp)
        {
            // Recorded box primitives and sampled poses. Intermediate rendered frames are unavailable.
            var pivot = lamp ? new Vector3(583.1512f, 9.30083752f, 112.793457f) :
                new Vector3(645.473267f, 9.26083851f, 110.480331f);
            var eye = lamp ? new Vector3(575.4103f, 9.987271f, 111.765923f) :
                new Vector3(638.571655f, 9.966671f, 106.830864f);
            var rotation = lamp ? new Quaternion(.0329654478f, .658310533f, -.0288787428f, .7514697f) :
                new Quaternion(.0386031643f, .515491843f, -.0232551321f, .8557086f);
            var center = lamp ? new Vector3(582.5f, 8.782845f, 113.5f) : new Vector3(645.5f, 8.782845f, 109.5f);
            var world = new World(pivot, eye - pivot, rotation);
            world.Boxes.Add(new Box(center, new Vector3(.5f)));
            var desired = (eye - pivot).Length();
            var query = new Model(world);
            var legacy = OrbitClearance.Solve(ref query, .3f, desired, desired);
            var legacySweeps = world.LegacySweeps;
            var rc = Update(new CinemachinePlacement(), ref query, desired);
            Assert.True(legacySweeps > 0);
            Assert.Equal(OrbitLimit.SweptContact, legacy.Limit);
            Assert.InRange(legacy.Distance, .3f, 1f);
            Assert.Equal(1, rc.Candidates);
            Assert.Equal(desired, rc.VisualTarget);
            Assert.Equal(desired, rc.Distance);
            Assert.Equal(OrbitPose.Clear, query.Endpoint(rc.Distance));
            Assert.Equal(legacySweeps, world.LegacySweeps);
        }

        [Fact]
        public void OpenGroundPreservesZoomAtAllPitchesAndLensSizes()
        {
            foreach (var aspect in new[] { .75f, 16f / 9f, 2.39f, 4f })
            foreach (var near in new[] { .1f, .3f, .4f })
            foreach (var pivotHeight in new[] { 0f, .0091f, .85f })
            foreach (var zoom in new[] { .35f, 1f, 1.5f, 3f })
            for (var pitch = 5; pitch <= 82; ++pitch)
            {
                var angle = pitch * MathF.PI / 180f;
                var backward = new Vector3(0, MathF.Sin(angle), MathF.Cos(angle));
                var rotation = Quaternion.CreateFromYawPitchRoll(MathF.PI, angle, 0f);
                var world = new World(Vector3.UnitY * pivotHeight, backward, rotation)
                {
                    LensExtent = new Vector3(near * aspect * .41421f, near * .41421f, .006f),
                    LensCenter = new Vector3(near * .05f, 0f, near)
                };
                world.Boxes.Add(new Box(new Vector3(0, -1, 0), new Vector3(100, 1, 100)));
                var query = new Model(world);
                var desired = 7.84f * zoom;
                var rc = Update(new CinemachinePlacement(), ref query, desired);
                Assert.Equal(desired, rc.Distance, 4);
                if (pivotHeight == 0f)
                    Assert.Equal(1, rc.Candidates); // Even an initial capsule overlap is not a camera hit.
                Assert.Equal(OrbitPose.Clear, query.Endpoint(rc.Distance));
                Assert.Equal(0, world.LegacySweeps);
            }
        }

        [Fact]
        public void PhysicalOrderChecksEachColliderAgainstThePreviouslyCorrectedPosition()
        {
            var world = Horizontal();
            // Reverse query order: both overlap the original eye, but moving in front
            // of the far wall puts the eye outside the short near wall too.
            world.Boxes.Add(new Box(new Vector3(0, 0, 7.67f), new Vector3(1, 1, .34f)));
            world.Boxes.Add(new Box(new Vector3(0, 0, 7.99f), new Vector3(1, 1, .10f)));
            var query = new Model(world);
            var order = new CinemachineCollision.CandidateOrder();
            var distance = order.DecollideCamera(ref query, 8f, .7f, out var count, out var unknown, out var overlap);
            Assert.Equal(new[] { 1, 0 }, world.CheckedCandidates);
            Assert.Equal(2, count);
            Assert.False(unknown);
            Assert.True(overlap);
            Assert.Equal(7.19f, distance, 4);
            Assert.Equal(OrbitPose.Clear, query.Endpoint(distance));
        }

        [Theory]
        [InlineData("wall", 0f, 0f, 7.94f, .50f, .60f, .15f, 0f)]
        [InlineData("eye", 0f, 0f, 8.015f, .025f, .025f, .025f, 0f)]
        [InlineData("corner", .31f, .11f, 7.70f, .02f, .03f, .025f, 0f)]
        [InlineData("ceiling", 0f, .13f, 7.70f, .40f, .025f, .18f, 0f)]
        [InlineData("slope", 0f, -.17f, 7.70f, .50f, .10f, .35f, .35f)]
        [InlineData("terrain", 0f, -.124f, 7.70f, 1f, .04f, .85f, 0f)]
        [InlineData("stair", .15f, -.20f, 7.81f, .40f, .12f, .31f, 0f)]
        public void LensContactUsesOnlyTheDecolliderResult(
            string label, float x, float y, float z, float ex, float ey, float ez, float tilt)
        {
            var world = Horizontal();
            var query = new Model(world);
            var pipeline = new CinemachinePlacement();
            Assert.Equal(8f, Update(pipeline, ref query, 8f).Distance);
            world.Boxes.Add(new Box(new Vector3(x, y, z), new Vector3(ex, ey, ez), tilt));
            Assert.Equal(OrbitPose.Occupied, query.Endpoint(8f));
            var output = Update(pipeline, ref query, 8f, 2, inward: 1f);
            Assert.Equal(output.PhysicalTarget, output.Distance);
            Assert.Equal(0, world.LegacySweeps);
            if (label == "wall" || label == "eye")
            {
                Assert.True(output.Overlap);
                Assert.True(output.Distance < output.VisualDistance);
                Assert.Equal(OrbitPose.Clear, query.Endpoint(output.Distance));
            }
            if (label == "corner")
            {
                Assert.False(output.Overlap);
                Assert.Equal(8f, output.Distance);
                Assert.Equal(OrbitPose.Occupied, query.Endpoint(output.Distance));
            }
        }

        [Fact]
        public void BriefOcclusionFadeableGeometryAndDuplicateCallbacksFollowReference()
        {
            var world = Horizontal();
            var query = new Model(world);
            var pipeline = new CinemachinePlacement();
            Update(pipeline, ref query, 8f);
            world.Boxes.Add(new Box(new Vector3(0, 0, 2), Vector3.One * .2f, fadeable: true));
            world.Boxes.Add(new Box(new Vector3(0, 0, 4), Vector3.One * .2f));
            var held = Update(pipeline, ref query, 8f, 2, inward: .5f, occlusion: .15f);
            Assert.Equal(3.799f, held.VisualTarget, 4); // The ignored collider cannot hide a farther solid.
            Assert.Equal(8f, held.Distance);
            world.Boxes.RemoveAt(1);
            Assert.Equal(0f, Update(pipeline, ref query, 8f, 3, occlusion: .15f).OcclusionStart);
            world.Boxes.Add(new Box(new Vector3(0, 0, 4), Vector3.One * .2f));
            Assert.Equal(8f, Update(pipeline, ref query, 8f, 4, inward: .5f, occlusion: .15f).Distance);
            var damped = Update(pipeline, ref query, 8f, 6, inward: .5f, occlusion: .15f);
            Assert.InRange(damped.Distance, 3.8f, 7.9f);
            Assert.Equal(damped.Distance, Update(pipeline, ref query, 8f, 6, inward: .5f, occlusion: .15f).Distance, 5);
            world.Boxes.RemoveAt(1);
            var cleared = Update(pipeline, ref query, 8f, 7, inward: .5f);
            Assert.InRange(cleared.Distance, damped.Distance + .01f, 7.99f);
            pipeline.Reset();
            Assert.Equal(8f, Update(pipeline, ref query, 8f, 8).Distance);
        }

        [Fact]
        public void OffAxisEndpointContactDoesNotOverrideRepeatedPlacement()
        {
            var world = Horizontal();
            var query = new Model(world);
            var pipeline = new CinemachinePlacement();
            Update(pipeline, ref query, 8f);
            Assert.Equal(8f, Update(pipeline, ref query, 8f, 2).Distance);
            world.Boxes.Add(new Box(new Vector3(.31f, .11f, 7.70f), new Vector3(.02f, .03f, .025f)));
            var repeated = Update(pipeline, ref query, 8f, 2);
            Assert.Equal(8f, repeated.Distance);
            Assert.Equal(OrbitPose.Occupied, query.Endpoint(repeated.Distance));
            Assert.Equal(0, world.LegacySweeps);
        }

        [Fact]
        public void SaturationLeavesEndpointUnknownWithoutUsingLegacy()
        {
            var world = Horizontal();
            var query = new Model(world);
            var pipeline = new CinemachinePlacement();
            world.Saturated = true;
            var result = Update(pipeline, ref query, 8f);
            Assert.True(result.CandidatesUnknown);
            Assert.True(result.VisibilityUnknown);
            Assert.Equal(8f, result.Distance);
            Assert.Equal(OrbitPose.Unknown, query.Endpoint(result.Distance));
            Assert.Equal(0, world.LegacySweeps);
        }

        [Fact]
        public void RecordedVisualAndPhysicalDistancesAreNotReplacedByTheLegacyDistance()
        {
            const float intended = 7.839f, visual = 6.884f, physical = 5.231f, radius = .45f;
            const float inward = .5f, delta = .1f;
            var query = new LoggedContactQuery();
            var pipeline = new CinemachinePlacement();
            pipeline.Resolve(ref query, intended, radius, 1, 1f, delta, 0f, 0f, inward, .25f);

            // Model the two stage outputs at 84.298. Solve the reference damping
            // equation for the raw ray target, then supply a center-ray physical hit.
            var rawVisual = intended - (intended - visual) / (1f - MathF.Exp(-4.605170186f * delta / inward));
            query.VisualHit = rawVisual - CinemachineCollision.MinimumCastDistance + .001f;
            query.PhysicalHit = physical + radius;
            var result = pipeline.Resolve(ref query, intended, radius, 2, 1.1f, delta, 0f, 0f, inward, .25f);

            Assert.Equal(visual, result.VisualDistance, 3);
            Assert.Equal(physical, result.PhysicalTarget, 3);
            Assert.Equal(physical, result.Distance, 3);
        }

        private struct LoggedContactQuery : ICinemachineQueries
        {
            internal float VisualHit, PhysicalHit;

            public OrbitPose FocusRay(float start, float length, out float distance, out float normalAlongOrbit)
            {
                distance = VisualHit;
                normalAlongOrbit = -1f;
                return distance > 0f ? OrbitPose.Occupied : OrbitPose.Clear;
            }

            public int CollectCandidates(float distance, float radius, out bool uncertain)
            {
                uncertain = false;
                return PhysicalHit > 0f ? 1 : 0;
            }

            public bool CandidateRay(int index, float length, out float distance)
            {
                distance = PhysicalHit;
                return distance > 0f;
            }

            public OrbitPose CandidatePose(int index, float distance) => OrbitPose.Occupied;
        }

        private static CinemachinePlacementResult Update(CinemachinePlacement stage, ref Model query,
            float intended, int frame = 1, float inward = .12f, float occlusion = 0f) =>
            stage.Resolve(ref query, intended, query.Radius, frame, 1f + frame * .1f, .1f, occlusion, 0f, inward, .25f);

        private static World Horizontal() =>
            new World(Vector3.Zero, Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));

        private sealed class World
        {
            internal readonly List<Box> Boxes = new List<Box>();
            internal readonly List<int> CheckedCandidates = new List<int>();
            internal readonly List<int> Candidates = new List<int>();
            internal readonly Vector3 Focus, Backward;
            internal readonly Quaternion Rotation;
            internal Vector3 LensExtent = new Vector3(.296853065f, .124264091f, .006f);
            internal Vector3 LensCenter = new Vector3(0f, 0f, .3f);
            internal bool Saturated;
            internal int LegacySweeps;

            internal World(Vector3 focus, Vector3 backward, Quaternion rotation)
            {
                Focus = focus;
                Backward = Vector3.Normalize(backward);
                Rotation = rotation;
            }
        }

        private readonly struct Box
        {
            internal readonly Vector3 Center, Extent;
            internal readonly Quaternion Rotation;
            internal readonly bool Fadeable;

            internal Box(Vector3 center, Vector3 extent, float tilt = 0f, bool fadeable = false)
            {
                Center = center;
                Extent = extent;
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, tilt);
                Fadeable = fadeable;
            }

            internal bool EyeOverlap(Vector3 eye)
            {
                var local = Vector3.Transform(eye - Center, Quaternion.Conjugate(Rotation));
                var delta = Vector3.Max(Vector3.Abs(local) - Extent, Vector3.Zero);
                return delta.LengthSquared() <= .006f * .006f;
            }
        }

        // Deterministic translation of oriented boxes using separating axes. Unity
        // capsule collection is modeled by a conservative Minkowski box expansion.
        private static bool SweepBox(Vector3 center, Vector3 extent, Quaternion rotation,
            Vector3 direction, float length, Box obstacle, out float contact)
        {
            Span<Vector3> a = stackalloc Vector3[] { Vector3.Transform(Vector3.UnitX, rotation),
                Vector3.Transform(Vector3.UnitY, rotation), Vector3.Transform(Vector3.UnitZ, rotation) };
            Span<Vector3> b = stackalloc Vector3[] { Vector3.Transform(Vector3.UnitX, obstacle.Rotation),
                Vector3.Transform(Vector3.UnitY, obstacle.Rotation), Vector3.Transform(Vector3.UnitZ, obstacle.Rotation) };
            var delta = center - obstacle.Center;
            float enter = 0f, leave = length;
            for (var i = 0; i < 15; ++i)
            {
                var axis = i < 3 ? a[i] : i < 6 ? b[i - 3] : Vector3.Cross(a[(i - 6) / 3], b[(i - 6) % 3]);
                if (axis.LengthSquared() < 1e-10f)
                    continue;
                var sum = Support(a, extent, axis) + Support(b, obstacle.Extent, axis);
                var start = Vector3.Dot(delta, axis);
                var step = Vector3.Dot(direction, axis);
                if (MathF.Abs(step) < 1e-7f)
                {
                    if (MathF.Abs(start) <= sum)
                        continue;
                    contact = 0f;
                    return false;
                }
                var left = (-sum - start) / step;
                var right = (sum - start) / step;
                enter = MathF.Max(enter, MathF.Min(left, right));
                leave = MathF.Min(leave, MathF.Max(left, right));
                if (enter > leave)
                {
                    contact = 0f;
                    return false;
                }
            }

            contact = enter;
            return true;
        }

        private static float Support(Span<Vector3> basis, Vector3 extent, Vector3 axis) =>
            MathF.Abs(Vector3.Dot(basis[0], axis)) * extent.X +
            MathF.Abs(Vector3.Dot(basis[1], axis)) * extent.Y +
            MathF.Abs(Vector3.Dot(basis[2], axis)) * extent.Z;

        private struct Model : ICinemachineQueries, IOrbitCollision
        {
            private readonly World _world;
            private Vector3 NearOffset => Vector3.Transform(_world.LensCenter, _world.Rotation);
            internal float Radius => (Vector3.Abs(_world.LensCenter) + _world.LensExtent).Length();

            internal Model(World world) => _world = world;

            public OrbitPose FocusRay(float start, float length, out float distance, out float normalAlongOrbit)
            {
                distance = length;
                normalAlongOrbit = -1f;
                if (_world.Saturated)
                    return OrbitPose.Unknown;
                foreach (var box in _world.Boxes)
                    if (!box.Fadeable && SweepBox(Eye(start), Vector3.Zero, Quaternion.Identity,
                        _world.Backward, distance, box, out var hit) && hit > 0f)
                        distance = hit;
                return distance < length ? OrbitPose.Occupied : OrbitPose.Clear;
            }

            public int CollectCandidates(float distance, float radius, out bool uncertain)
            {
                uncertain = _world.Saturated;
                _world.Candidates.Clear();
                for (var i = 0; i < _world.Boxes.Count; ++i)
                {
                    var box = _world.Boxes[i];
                    if (!box.Fadeable && SweepBox(_world.Focus, Vector3.One * radius, Quaternion.Identity,
                        _world.Backward, distance, box, out _))
                        _world.Candidates.Add(i);
                }
                return _world.Candidates.Count;
            }

            public bool CandidateRay(int index, float length, out float distance) =>
                SweepBox(_world.Focus, Vector3.Zero, Quaternion.Identity, _world.Backward, length,
                    _world.Boxes[_world.Candidates[index]], out distance) && distance > 0f;

            public OrbitPose CandidatePose(int index, float distance)
            {
                _world.CheckedCandidates.Add(_world.Candidates[index]);
                return Occupied(Eye(distance), _world.Boxes[_world.Candidates[index]]) ? OrbitPose.Occupied : OrbitPose.Clear;
            }

            public OrbitPose Endpoint(float distance)
            {
                if (_world.Saturated)
                    return OrbitPose.Unknown;
                foreach (var box in _world.Boxes)
                    if (!box.Fadeable && Occupied(Eye(distance), box))
                        return OrbitPose.Occupied;
                return OrbitPose.Clear;
            }

            public OrbitPose Pose(float distance) => Endpoint(distance);
            public float Sweep(float start, float end)
            {
                ++_world.LegacySweeps;
                return start + SweepFrom(Eye(start), Eye(end));
            }
            private Vector3 Eye(float distance) => _world.Focus + _world.Backward * distance;

            private bool Occupied(Vector3 eye, Box box) => box.EyeOverlap(eye) ||
                SweepBox(eye + NearOffset, _world.LensExtent, _world.Rotation, _world.Backward, 0f, box, out _);

            private float SweepFrom(Vector3 origin, Vector3 end)
            {
                if (_world.Saturated)
                    return float.NaN;
                var travel = end - origin;
                var length = travel.Length();
                if (length == 0f)
                    return 0f;
                var direction = travel / length;
                var hit = length;
                foreach (var box in _world.Boxes)
                {
                    if (box.Fadeable)
                        continue;
                    if (SweepBox(origin + NearOffset, _world.LensExtent, _world.Rotation, direction, length, box, out var slab))
                        hit = MathF.Min(hit, slab);
                    if (SweepBox(origin, Vector3.One * .006f, Quaternion.Identity, direction, length, box, out var eye))
                        hit = MathF.Min(hit, eye);
                }
                return hit == length ? length : MathF.Max(0f, hit - .006f);
            }
        }
    }
}
