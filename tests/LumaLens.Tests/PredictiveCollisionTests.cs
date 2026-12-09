using System;
using System.Numerics;
using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class PredictiveCollisionTests
    {
        private const float NearPlane = 0.3f;
        private const float Skin = 0.006f;

        [Theory]
        [InlineData(-48f, 5f, 82f)]
        [InlineData(48f, 5f, 82f)]
        [InlineData(-48f, 12f, 44f)]
        [InlineData(48f, 12f, 44f)]
        public void BothBranchesRespectCurrentPitchLimits(float branch, float low, float high)
        {
            AssertNotReady(Command(low, low, branch: branch, low: low, high: high), 5);
            AssertNotReady(Command(high, high, branch: branch, low: low, high: high), 6);
            AssertNotReady(Command(low - 0.8f, low, branch: branch, low: low, high: high), 5);
            AssertNotReady(Command(high + 0.8f, high, branch: branch, low: low, high: high), 6);
            AssertNotReady(Command(low, low, branch: branch, low: low, high: low), 5);
            AssertNotReady(Command(low, low, branch: branch, low: low, high: low), 6);

            var shallow = Candidate(Command(low + 1f, low, branch: branch, low: low, high: high), 5);
            Assert.InRange(shallow.Pitch, low, low + 0.99f);
            var steep = Candidate(Command(high - 1f, high, branch: branch, low: low, high: high), 6);
            Assert.InRange(steep.Pitch, high - 0.99f, high);
        }

        [Fact]
        public void NativeYawWrapDoesNotInvertCommandAndDiagonalMotionFollowsNativeLerp()
        {
            var command = Command(77f, 82f, 359f, 2f);
            var pose = Candidate(command, 1);
            Assert.InRange(OrbitCommand.DeltaYaw(359f, pose.Yaw), 0.05f, 3.01f);
            Assert.InRange(pose.Pitch, 77.01f, 82f);
            AssertNotReady(command, 2);
            Assert.Equal(FeelerStatus.Ineligible, command.Candidate(LyraPrediction.Channel(1), 0f, -2f, out _));
        }

        [Fact]
        public void NextNativeScopesUseTheirFramingRatherThanReusingGroundPivot()
        {
            var camera = Command(41f, 8f, framing: true, distance: 9f);
            var pose = Candidate(camera, 5);
            Assert.InRange(pose.Pitch, 20.99f, 40.99f);
            Assert.True(pose.Pivot.Y > camera.Pivot.Y + 0.05f);
            Assert.Equal(camera.Pivot.X, pose.Pivot.X);
            Assert.Equal(camera.Pivot.Z, pose.Pivot.Z);
            var without = Candidate(Command(41f, 8f, framing: false, distance: 9f), 5);
            Assert.Equal(0f, without.Pivot.Y);
        }

        [Fact]
        public void UnobstructedLevelTerrainStaysClearAcrossPitchZoomAndLiveLensGeometry()
        {
            foreach (var pitch in new[] { 5f, 7f, 9f, 20f, 35f, 40f, 42f, 45f, 60f, 81.9f, 82f })
            foreach (var desired in new[] { 1.36f, 4.76f, 13.6f, 40.8f })
            foreach (var framing in new[] { false, true })
            foreach (var aspect in new[] { 16f / 9f, 21f / 9f, 32f / 9f })
            foreach (var near in new[] { 0.15f, 0.3f, 0.45f })
            {
                var world = new World { Floor = true, Aspect = aspect, Near = near };
                foreach (var turn in new[] { (0f, 0f), (0f, 18f), (6f, 0f), (-6f, 0f) })
                {
                    var prediction = new LyraPrediction();
                    var command = Command(pitch, Math.Clamp(pitch + turn.Item1, 5f, 82f), 0f, turn.Item2, distance: desired, framing: framing, floor: 0f);
                    var ray = new CandidatePose(command.Pivot, command.Rendered, desired, pitch, 0f);
                    var hard = world.Query(ray, out var unknown);
                    if (!LyraPrediction.Certified(hard, desired, unknown) || hard.Distance < desired)
                        continue; // At a very close zoom the actual slab can reach the floor.
                    prediction.Begin(0, command);
                    Assert.Equal(1f, prediction.Evaluate(command, ref world, out var failed));
                    Assert.False(failed);
                    prediction.Blend(0f, 0.016f, 0.12f, 0.25f);
                    Assert.Equal(desired, prediction.Apply(desired, desired, hard));
                }
            }
        }

        [Theory]
        [InlineData(16.6150551f, 10.6356812f, -190.0177f, 585.7948f, 99.51398f, 584.426453f, 11.5423107f, 106.899948f)]
        [InlineData(7.176433f, 5.72550964f, -189.6911f, 585.7289f, 99.01217f, 584.4065f, 10.2801208f, 106.676453f)]
        [InlineData(5.89465475f, 5.72550964f, -189.6911f, 585.6625f, 98.5087662f, 584.3483f, 10.1058979f, 106.194725f)]
        public void RecordedShallowLagCannotSendTheDownwardChannelBelowTheSelectedPitch(
            float rendered, float selected, float yaw, float x, float z, float eyeX, float eyeY, float eyeZ)
        {
            // Replay the recorded look directions and framing settings. The
            // archive does not contain the length of directionSmooth here or
            // complete terrain geometry, so use a unit vector and a level floor.
            const float floorY = 8.300003f;
            const float lift = 1.000836f;
            var pivot = new OrbitVector(x, 9.30084f, z);
            var eye = new OrbitVector(eyeX, eyeY, eyeZ);
            var aim = (eye - pivot).Unit;
            var command = new OrbitCommand(pivot, aim, aim, (float)Math.Sqrt((eye - pivot).LengthSquared),
                -48f, 5f, 82f, selected, yaw, floorY, lift, new FramingSettings(true, lift, 89f, 90f), null, 0.016f, 0.016f);
            var pose = Candidate(command, 5);
            Assert.InRange(pose.Pitch, selected - 0.002f, rendered);
            var world = new World { Floor = true, FloorY = floorY, Near = NearPlane, Aspect = 2.39f };
            var state = new LyraPrediction();
            state.Begin(0, command);
            Assert.Equal(1f, state.Evaluate(command, ref world, out _));
        }

        [Fact]
        public void RecordedPlantPotAffectsOnlyAnObstructedPoseOnACommandedTurn()
        {
            // Use the logged BoxCollider bounds and camera pivot. The export
            // does not contain full input history, so the two other commands
            // are controlled variations of this recorded setup.
            var pivot = new OrbitVector(585.6625f, 9.30084f, 98.5087662f);
            var world = new World
            {
                Center = new Vector3(584.5f, 9.786766f, 99.5f), Half = new Vector3(0.5f), Near = NearPlane, Aspect = 2.39f
            };
            var state = new LyraPrediction();
            var still = Command(5.895f, 5.895f, -189.6911f, -189.6911f, distance: 7.838945f, pivot: pivot, floor: pivot.Y);
            state.Begin(0, still);
            Assert.Equal(1f, state.Evaluate(still, ref world, out _));
            Assert.Equal(0, world.Queries);
            var away = Command(5.895f, 5.895f, -189.6911f, -170f, distance: 7.838945f, pivot: pivot, floor: pivot.Y);
            state.Begin(1, away);
            Assert.Equal(1f, state.Evaluate(away, ref world, out _));
            var toward = Command(5.895f, 5.895f, -189.6911f, -244f, distance: 7.838945f, pivot: pivot, floor: pivot.Y);
            state.Begin(2, toward);
            var goal = state.Evaluate(toward, ref world, out var failed);
            Assert.False(failed);
            var closeStatus = toward.Candidate(LyraPrediction.Channel(2), 0f, -74f, out var closePose);
            var farStatus = toward.Candidate(LyraPrediction.Channel(4), 0f, -74f, out var farPose);
            var closeHit = world.Query(closePose, out _);
            var farHit = world.Query(farPose, out _);
            Assert.True(goal >= 0.25f && goal <= 0.99f,
                $"goal={goal}; near={closeStatus} yaw {closePose.Yaw}: {closeHit.Limit}/{closeHit.Distance}; far={farStatus} yaw {farPose.Yaw}: {farHit.Limit}/{farHit.Distance}");
            state.Blend(toward.Distance * (1f - goal), 0.016f, 0.12f, 0.25f);
            var applied = state.Correction;
            Assert.InRange(applied, 0.001f, toward.Distance * (1f - goal) - 0.001f);
            state.Begin(3, away);
            Assert.Equal(1f, state.Evaluate(away, ref world, out _));
            state.Blend(0f, 0.016f, 0.12f, 0.25f);
            Assert.InRange(state.Correction, 0.001f, applied - 0.001f);
        }

        [Fact]
        public void BlendIsContinuousAcrossQueryChurnZoomAndDuplicateCallbacks()
        {
            var state = new LyraPrediction();
            var command = Command(42f, 42f);
            Assert.True(state.Begin(0, command));
            state.Blend(6f, 0.016f, 0.12f, 0.25f);
            Assert.InRange(state.Correction, 0.79f, 0.81f);
            Assert.False(state.Begin(0, command));
            var correction = state.Correction;
            Assert.Equal(9f - correction, state.Apply(9f, 9f, new OrbitClearanceResult(9f, 0.3f, OrbitLimit.Clear)));
            Assert.Equal(15f - correction, state.Apply(15f, 15f, new OrbitClearanceResult(15f, 0.3f, OrbitLimit.Clear)));
            Assert.Equal(0.309f, state.Apply(15f, 15f, new OrbitClearanceResult(0.309f, 0.3f, OrbitLimit.SweptContact)));
            Assert.Equal(8.5f, state.Apply(9f, 9f, new OrbitClearanceResult(9f, 8.5f, OrbitLimit.Clear)));
            state.Blend(6f, float.NaN, 0.12f, 0.25f);
            Assert.Equal(correction, state.Correction);
            state.Blend(6f, -5f, 0.12f, 0.25f);
            Assert.Equal(correction, state.Correction);
            state.Blend(6f, 2f, 0.12f, 0.25f);
            Assert.InRange(state.Correction, 1f, 2.2f);
            for (var i = 0; i < 20; i++)
            {
                var prior = state.Correction;
                state.Blend(i % 2 == 0 ? 0f : 6f, 0.016f, 0.12f, 0.25f);
                Assert.InRange(Math.Abs(state.Correction - prior), 0f, 0.8f);
            }
            state.Blend(0f, 0.016f, 0.12f, 0f);
            Assert.Equal(0f, state.Correction);
        }

        [Fact]
        public void CadenceRechecksHitsAndInvalidatesStaleMisses()
        {
            var state = new LyraPrediction();
            var pose = new CandidatePose(default, new OrbitVector(1f, 0f, 0f), 9f, 5f, 10f);
            for (var index = 1; index < LyraPrediction.ChannelCount; index++)
            {
                Assert.True(state.Due(index, pose));
                var interval = LyraPrediction.Channel(index).Interval;
                Assert.Equal(index <= 2 ? 3 : index <= 4 ? 5 : 4, interval);
                for (var i = 0; i < interval; i++)
                    Assert.False(state.Due(index, pose));
                Assert.True(state.Due(index, pose));
                state.AcceptHit(index);
                Assert.True(state.Due(index, pose));
                state.Ineligible(index);
                Assert.True(state.Due(index, pose));
                Assert.True(state.Due(index, new CandidatePose(new OrbitVector(0.1f, 0f, 0f), pose.Backward, 9f, 5f, 10f)));
            }
        }

        [Fact]
        public void UncertaintyAndExceptionsCannotCreateNewRestrictionsOrDisableHardClamp()
        {
            var command = Command(42f, 42f, 0f, 30f);
            var state = new LyraPrediction();
            var world = new World { Failure = 1 };
            state.Begin(0, command);
            Assert.Equal(1f, state.Evaluate(command, ref world, out var failed));
            Assert.False(failed);
            world.Failure = 2;
            state.Ineligible(1);
            state.Ineligible(3);
            state.Begin(1, command);
            Assert.Equal(1f, state.Evaluate(command, ref world, out failed));
            Assert.True(failed);
            state.Blend(0f, 0.016f, 0.12f, 0.25f);
            Assert.Equal(2.1f, state.Apply(9f, 9f, new OrbitClearanceResult(2.1f, 0.3f, OrbitLimit.Visibility)));
        }

        [Theory]
        [InlineData(0f, 3f, -4f, 4f, 6f, 0.10f)] // Wall.
        [InlineData(0f, 4f, -2f, 4f, 0.10f, 4f)] // Ceiling.
        [InlineData(0f, 1f, -2f, 2f, 0.95f, 0.40f)] // Stair riser.
        public void NativeHardPathStillClampsModeledOverheadAndInterveningSolids(
            float x, float y, float z, float width, float height, float depth)
        {
            var world = new World
            {
                Near = NearPlane, Aspect = 16f / 9f, Center = new Vector3(x, y, z), Half = new Vector3(width, height, depth)
            };
            var command = Command(38f, 38f, distance: 9f, framing: true);
            var pose = new CandidatePose(command.Pivot, command.Rendered, 9f, 38f, 0f);
            var hard = world.Query(pose, out var unknown);
            Assert.False(unknown);
            Assert.True(LyraPrediction.Certified(hard, pose.Distance, unknown));
            Assert.InRange(hard.Distance, NearPlane, 8.99f);
            var state = new LyraPrediction();
            Assert.Equal(hard.Distance, state.Apply(pose.Distance, pose.Distance, hard));
        }

        [Fact]
        public void UphillTerrainStillClampsTheHardPose()
        {
            var world = new World { Floor = true, FloorNormal = Vector3.Normalize(new Vector3(0f, 1f, 0.75f)), Near = NearPlane, Aspect = 2.39f };
            var command = Command(22f, 22f, distance: 9f, pivot: new OrbitVector(0f, 1.2f, 0f));
            var pose = new CandidatePose(command.Pivot, command.Rendered, 9f, 22f, 0f);
            var hard = world.Query(pose, out var unknown);
            Assert.True(LyraPrediction.Certified(hard, pose.Distance, unknown));
            Assert.InRange(hard.Distance, NearPlane, 8.99f);
        }

        private static void AssertNotReady(OrbitCommand command, int index) =>
            Assert.NotEqual(FeelerStatus.Clear, command.Candidate(LyraPrediction.Channel(index), 0f, 0f, out _));

        private static CandidatePose Candidate(OrbitCommand command, int index)
        {
            Assert.Equal(FeelerStatus.Clear, command.Candidate(LyraPrediction.Channel(index), 0f, 0f, out var pose));
            return pose;
        }

        private static OrbitCommand Command(float rendered, float selected, float yaw = 0f, float targetYaw = 0f,
            float branch = -48f, float low = 5f, float high = 82f, float distance = 9f, bool framing = false,
            float floor = 0f, OrbitVector? pivot = null)
        {
            var settings = new FramingSettings(framing, 0.9f, 15f, 45f);
            var lift = settings.Elevation(rendered, null);
            var position = pivot ?? new OrbitVector(0f, floor + lift, 0f);
            var seed = new OrbitCommand(position, default, default, distance, branch, low, high, rendered, yaw,
                floor, lift, settings, null, 0.016f, 0.016f);
            var current = seed.Goal();
            return new OrbitCommand(position, current, current, distance, branch, low, high, selected, targetYaw,
                floor, lift, settings, null, 0.016f, 0.016f);
        }

        private struct World : ICandidateWorld
        {
            internal bool Floor;
            internal float FloorY, Near, Aspect;
            internal Vector3 Center, Half, FloorNormal;
            internal int Queries, Failure;

            public OrbitClearanceResult Query(in CandidatePose pose, out bool unknown)
            {
                Queries++;
                if (Failure == 2)
                    throw new InvalidOperationException("Modeled physics failure");
                unknown = false;
                var back = new Vector3(pose.Backward.X, pose.Backward.Y, pose.Backward.Z);
                var pivot = new Vector3(pose.Pivot.X, pose.Pivot.Y, pose.Pivot.Z);
                var right = Vector3.Normalize(Vector3.Cross(-back, Vector3.UnitY));
                var up = Vector3.Cross(back, right);
                var halfHeight = Near * 0.41421356f;
                var slab = new Vector3(halfHeight * Aspect, halfHeight, Skin);
                var center = pivot - back * Near;
                var plane = Half == default ? Interval.Empty : Box(center, back, right, up, slab);
                var eye = Half == default ? Interval.Empty : Box(pivot, back, right, up, new Vector3(Skin));
                var floor = Interval.Empty;
                var sight = Half == default ? Interval.Empty : Box(pivot, back, right, up, Vector3.Zero);
                var visible = sight.Start > 0f ? Math.Max(0.02f, Math.Min(pose.Distance, sight.Start - Skin)) : pose.Distance;
                if (Floor)
                {
                    var normal = FloorNormal == default ? Vector3.UnitY : FloorNormal;
                    var speed = Vector3.Dot(back, normal);
                    var ground = Vector3.Dot(new Vector3(0f, FloorY, 0f), normal);
                    var support = Math.Abs(Vector3.Dot(right, normal)) * slab.X + Math.Abs(Vector3.Dot(up, normal)) * slab.Y +
                        Math.Abs(Vector3.Dot(back, normal)) * slab.Z;
                    var slabStart = ground - Vector3.Dot(center, normal) + support;
                    var eyeStart = ground - Vector3.Dot(pivot, normal) + Skin;
                    if (speed > 1e-6f)
                        floor = new Interval(float.NegativeInfinity, Math.Max(slabStart, eyeStart) / speed);
                    else if (speed < -1e-6f)
                    {
                        floor = new Interval(Math.Max(slabStart, eyeStart) / speed, float.PositiveInfinity);
                        var ray = (ground - Vector3.Dot(pivot, normal)) / speed;
                        if (ray > 0f)
                            visible = Math.Max(0.02f, Math.Min(visible, ray - Skin));
                    }
                }
                var orbit = new Model(plane, eye, floor, Failure == 1);
                var result = OrbitClearance.Solve(ref orbit, Math.Min(pose.Distance, Near), pose.Distance, visible);
                unknown = orbit.OverlapUnknown;
                if (Failure == 1)
                {
                    // The hard solver still returns a conservative boundary,
                    // but this result cannot certify a new soft restriction.
                    Assert.Equal(OrbitLimit.EndOverlap, result.Limit);
                    Assert.True(unknown);
                    Assert.True(result.Distance < pose.Distance);
                }
                return result;
            }

            // Continuous SAT for the translating OBB and recorded AABB.
            private Interval Box(Vector3 origin, Vector3 travel, Vector3 right, Vector3 up, Vector3 extent)
            {
                var directions = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
                var local = new[] { right, up, travel };
                var bounds = Half;
                var relative = origin - Center;
                var start = float.NegativeInfinity;
                var end = float.PositiveInfinity;
                foreach (var axis in directions)
                {
                    if (!Project(axis))
                        return Interval.Empty;
                    foreach (var basis in local)
                        if (!Project(Vector3.Cross(axis, basis)))
                            return Interval.Empty;
                }
                foreach (var basis in local)
                    if (!Project(basis))
                        return Interval.Empty;
                return new Interval(start, end);

                bool Project(Vector3 axis)
                {
                    if (axis.LengthSquared() < 1e-10f)
                        return true;
                    var support = Vector3.Dot(Vector3.Abs(axis), bounds) + Math.Abs(Vector3.Dot(right, axis)) * extent.X +
                        Math.Abs(Vector3.Dot(up, axis)) * extent.Y + Math.Abs(Vector3.Dot(travel, axis)) * extent.Z;
                    var speed = Vector3.Dot(travel, axis);
                    var position = Vector3.Dot(relative, axis);
                    if (Math.Abs(speed) < 1e-7f)
                        return Math.Abs(position) <= support;
                    var a = (-support - position) / speed;
                    var b = (support - position) / speed;
                    start = Math.Max(start, Math.Min(a, b));
                    end = Math.Min(end, Math.Max(a, b));
                    return start <= end;
                }
            }

            public void Observe(int index, FeelerStatus status, int countdown, float fraction, in CandidatePose pose) { }
        }

        private readonly struct Interval
        {
            internal static Interval Empty => new Interval(float.PositiveInfinity, float.NegativeInfinity);
            internal readonly float Start, End;
            internal Interval(float start, float end) => (Start, End) = (start, end);
            internal bool Contains(float distance) => distance >= Start && distance <= End;
            internal float Clip(float start, float end) => Start > start && Start < end ? Math.Max(start, Start - Skin) : end;
        }

        private struct Model : IOrbitCollision
        {
            private readonly Interval _plane, _eye, _floor;
            private readonly bool _saturatedEnd;
            internal bool OverlapUnknown;
            internal Model(Interval plane, Interval eye, Interval floor, bool saturatedEnd) : this() =>
                (_plane, _eye, _floor, _saturatedEnd) = (plane, eye, floor, saturatedEnd);
            public OrbitPose Pose(float distance)
            {
                if (_saturatedEnd && distance >= 5f)
                {
                    OverlapUnknown = true;
                    return OrbitPose.Unknown;
                }
                return _plane.Contains(distance) || _eye.Contains(distance) || _floor.Contains(distance)
                    ? OrbitPose.Occupied : OrbitPose.Clear;
            }
            public float Sweep(float start, float end) => _plane.Clip(start, _eye.Clip(start, _floor.Clip(start, end)));
        }
    }
}
