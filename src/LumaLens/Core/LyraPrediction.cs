using System;

namespace LumaLens.Core
{
    internal enum FeelerStatus { Ineligible, Unreachable, Skipped, Clear, Uncertain, Confirmed }

    internal readonly struct OrbitVector
    {
        internal readonly float X, Y, Z;
        internal OrbitVector(float x, float y, float z) => (X, Y, Z) = (x, y, z);
        internal float LengthSquared => X * X + Y * Y + Z * Z;
        internal OrbitVector Unit => LengthSquared > 1e-10f ? this * (1f / (float)Math.Sqrt(LengthSquared)) : default;
        public static OrbitVector operator +(OrbitVector a, OrbitVector b) => new OrbitVector(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static OrbitVector operator -(OrbitVector a, OrbitVector b) => new OrbitVector(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static OrbitVector operator *(OrbitVector a, float scale) => new OrbitVector(a.X * scale, a.Y * scale, a.Z * scale);
    }

    internal readonly struct OrbitCommand
    {
        internal readonly OrbitVector Pivot, Rendered, NativeDirection;
        internal readonly float Distance, BaseAngle, Low, High, SelectedPitch, SelectedYaw, TargetY, Lift, DeltaTime, NativeStep;
        internal readonly FramingSettings Framing;
        internal readonly float? TorsoRise;
        internal bool Valid => Distance > 0f && NativeStep > 0f;

        internal OrbitCommand(OrbitVector pivot, OrbitVector rendered, OrbitVector nativeDirection, float distance,
            float baseAngle, float low, float high, float pitch, float yaw, float targetY, float lift,
            FramingSettings framing, float? torsoRise, float deltaTime, float smoothDeltaTime)
        {
            (Pivot, Rendered, NativeDirection, BaseAngle, Low, High, SelectedPitch, SelectedYaw, TargetY, Lift,
                Framing, TorsoRise, DeltaTime) =
                (pivot, rendered, nativeDirection, baseAngle, low, high, pitch, yaw, targetY, lift, framing, torsoRise, deltaTime);
            Distance = CameraMath.Finite(distance) && CameraMath.Finite(baseAngle) && CameraMath.Finite(low) &&
                CameraMath.Finite(high) && low <= high && CameraMath.Finite(pitch) && CameraMath.Finite(yaw) &&
                CameraMath.Finite(targetY) && CameraMath.Finite(lift) && CameraMath.Finite(nativeDirection.LengthSquared) &&
                nativeDirection.LengthSquared > 1e-6f && (nativeDirection.Unit - rendered).LengthSquared < 1e-5f ? distance : 0f;
            // The verified native Update uses this coefficient for both focus and direction.
            NativeStep = CameraMath.Finite(smoothDeltaTime) && smoothDeltaTime > 0f && smoothDeltaTime <= 0.1f
                ? Math.Min(1f, 15f * smoothDeltaTime) : 0f;
        }

        internal float RenderedPitch => FramingSettings.ViewingAngle(-Rendered.X, -Rendered.Y, -Rendered.Z);
        internal float Yaw(OrbitVector direction) => (float)(Math.Atan2(direction.X, direction.Z) * 180d / Math.PI) -
            (CameraMath.UsesNegativeOrbit(BaseAngle) ? 180f : 0f);
        internal static float DeltaYaw(float from, float to)
        {
            var delta = (to - from) % 360f;
            return delta > 180f ? delta - 360f : delta < -180f ? delta + 360f : delta;
        }

        internal OrbitVector Goal()
        {
            var relative = CameraMath.RelativeAngle(SelectedPitch, BaseAngle, 0f);
            var orbit = (BaseAngle + CameraMath.GuardOrbitPitch(BaseAngle, relative)) * Math.PI / 180d;
            var yaw = (SelectedYaw % 360f) * Math.PI / 180d;
            var z = Math.Sin(orbit);
            return new OrbitVector((float)(Math.Sin(yaw) * z), (float)Math.Cos(orbit), (float)(Math.Cos(yaw) * z));
        }

        internal FeelerStatus Candidate(LyraPrediction.Feeler channel, float recentPitch, float recentYaw, out CandidatePose pose)
        {
            pose = default;
            var pitch = RenderedPitch;
            var renderedYaw = Yaw(Rendered);
            var pitchRemaining = SelectedPitch - pitch;
            var yawRemaining = DeltaYaw(renderedYaw, SelectedYaw);
            var vertical = channel.Pitch != 0;
            // +20 in the Lyra table lowers this game's viewing angle.
            var offset = vertical ? -channel.Pitch : channel.Yaw;
            var remaining = vertical ? pitchRemaining : yawRemaining;
            var recent = vertical ? recentPitch : recentYaw;
            if (!Valid || pitch < Low - 0.05f || pitch > High + 0.05f ||
                (vertical && High - Low <= 0.05f) ||
                (!vertical && Rendered.X * Rendered.X + Rendered.Z * Rendered.Z < 1e-5f))
                return FeelerStatus.Unreachable;
            if (Math.Abs(remaining) < 0.10f)
                return FeelerStatus.Unreachable;
            if (remaining * offset <= 0f || recent * offset < -0.05f * Math.Abs(offset))
                return FeelerStatus.Ineligible;

            // Sample the same normalized direction lerp used by native Update,
            // holding the verified command and tracking origin fixed. Candidate
            // yaw and pitch therefore advance together for diagonal input.
            var goal = Goal();
            var direction = NativeDirection;
            var focus = Pivot.Y;
            var elevation = Lift;
            var requestedLift = Framing.Elevation(SelectedPitch, TorsoRise);
            var maximum = Math.Min(Math.Abs(remaining), Math.Abs(offset));
            var found = false;
            var command = this;
            for (var step = 0; step < 4; step++)
            {
                elevation = FramingSettings.SmoothElevation(elevation, requestedLift, DeltaTime);
                var nextFocus = focus + (TargetY + elevation - focus) * NativeStep;
                var nextDirection = direction + (goal - direction) * NativeStep;
                if (!TryStep(nextDirection, nextFocus, out var next))
                {
                    // Keep a reachable intermediate pose if the full native
                    // step would go beyond this feeler's angular budget.
                    var lower = 0f;
                    var upper = 1f;
                    for (var split = 0; split < 8; split++)
                    {
                        var middle = (lower + upper) * 0.5f;
                        if (!TryStep(direction + (nextDirection - direction) * middle,
                            focus + (nextFocus - focus) * middle, out next))
                            upper = middle;
                        else
                        {
                            lower = middle;
                            if (Significant(next))
                            {
                                pose = next;
                                found = true;
                            }
                        }
                    }
                    break;
                }
                if (Significant(next))
                {
                    pose = next;
                    found = true;
                }
                (focus, direction) = (nextFocus, nextDirection);
            }
            return found ? FeelerStatus.Clear : FeelerStatus.Unreachable;

            bool TryStep(OrbitVector raw, float y, out CandidatePose candidate)
            {
                candidate = default;
                var backward = raw.Unit;
                var candidatePitch = FramingSettings.ViewingAngle(-backward.X, -backward.Y, -backward.Z);
                var candidateYaw = command.Yaw(backward);
                var travel = vertical ? candidatePitch - pitch : DeltaYaw(renderedYaw, candidateYaw);
                if (!CameraMath.Finite(candidatePitch) || candidatePitch < command.Low || candidatePitch > command.High ||
                    travel * offset < -0.0001f || Math.Abs(travel) > maximum + 0.001f)
                    return false;
                candidate = new CandidatePose(new OrbitVector(command.Pivot.X, y, command.Pivot.Z), backward, command.Distance, candidatePitch, candidateYaw);
                return true;
            }

            bool Significant(CandidatePose candidate) =>
                Math.Abs(vertical ? candidate.Pitch - pitch : DeltaYaw(renderedYaw, candidate.Yaw)) >= 0.05f;
        }
    }

    internal readonly struct CandidatePose
    {
        internal readonly OrbitVector Pivot, Backward;
        internal readonly float Distance, Pitch, Yaw;
        internal CandidatePose(OrbitVector pivot, OrbitVector backward, float distance, float pitch, float yaw) =>
            (Pivot, Backward, Distance, Pitch, Yaw) = (pivot, backward, distance, pitch, yaw);
    }

    internal interface ICandidateWorld
    {
        OrbitClearanceResult Query(in CandidatePose pose, out bool visibilityUnknown);
        void Observe(int index, FeelerStatus status, int countdown, float fraction, in CandidatePose pose);
    }

    internal sealed class LyraPrediction
    {
        private static readonly Feeler[] Channels =
        {
            new Feeler(0, 0, 1f, 0),
            new Feeler(0, 16, 0.75f, 3), new Feeler(0, -16, 0.75f, 3),
            new Feeler(0, 32, 0.50f, 5), new Feeler(0, -32, 0.50f, 5),
            new Feeler(20, 0, 1f, 4), new Feeler(-20, 0, 0.50f, 4)
        };

        private readonly int[] _countdowns = new int[Channels.Length];
        private readonly CandidatePose[] _lastProbes = new CandidatePose[Channels.Length];
        private int _frame = -1;
        private bool _hasCommand;
        private OrbitCommand _previous;
        internal float RecentPitch { get; private set; }
        internal float RecentYaw { get; private set; }
        internal float Correction { get; private set; }
        internal static int ChannelCount => Channels.Length;
        internal static Feeler Channel(int index) => Channels[index];

        internal void Reset()
        {
            Array.Clear(_countdowns, 0, _countdowns.Length);
            Array.Clear(_lastProbes, 0, _lastProbes.Length);
            _hasCommand = false;
            Correction = RecentPitch = RecentYaw = 0f;
        }

        internal bool Begin(int frame, in OrbitCommand command)
        {
            if (frame == _frame)
                return false;
            if (_hasCommand && (frame != _frame + 1 || (command.Valid &&
                ((command.Pivot - _previous.Pivot).LengthSquared > 100f || command.BaseAngle != _previous.BaseAngle))))
                Reset();
            _frame = frame;
            RecentPitch = command.Valid && _hasCommand ? command.SelectedPitch - _previous.SelectedPitch : 0f;
            RecentYaw = command.Valid && _hasCommand ? OrbitCommand.DeltaYaw(_previous.SelectedYaw, command.SelectedYaw) : 0f;
            _hasCommand = command.Valid;
            _previous = command;
            return true;
        }

        internal void Ineligible(int index)
        {
            _countdowns[index] = 0;
            _lastProbes[index] = default;
        }

        internal bool Due(int index, in CandidatePose pose)
        {
            var previous = _lastProbes[index];
            if (_countdowns[index] > 0 && Math.Abs(pose.Distance - previous.Distance) < 0.025f &&
                (pose.Pivot - previous.Pivot).LengthSquared < 0.0025f &&
                (pose.Backward - previous.Backward).LengthSquared < 0.000019f)
            {
                _countdowns[index]--;
                return false; // Only nonrestricting results are skipped; a confirmed hit is always due.
            }
            _lastProbes[index] = pose;
            _countdowns[index] = Channels[index].Interval;
            return true;
        }

        internal void AcceptHit(int index) => _countdowns[index] = 0;
        internal int Countdown(int index) => _countdowns[index];

        internal float Evaluate<T>(in OrbitCommand command, ref T world, out bool failed) where T : struct, ICandidateWorld
        {
            var soft = 1f;
            try
            {
                for (var index = 1; index < ChannelCount; index++)
                {
                    var channel = Channel(index);
                    var status = command.Candidate(channel, RecentPitch, RecentYaw, out var pose);
                    var fraction = 1f;
                    if (status != FeelerStatus.Clear)
                        Ineligible(index);
                    else if (!Due(index, pose))
                        status = FeelerStatus.Skipped;
                    else
                    {
                        var candidate = world.Query(pose, out var unknown);
                        fraction = Weighted(candidate, pose.Distance, channel.Weight, unknown);
                        if (!Certified(candidate, pose.Distance, unknown))
                            status = FeelerStatus.Uncertain;
                        else if (fraction < 1f)
                        {
                            status = FeelerStatus.Confirmed;
                            AcceptHit(index);
                            soft = Math.Min(soft, fraction);
                        }
                    }
                    world.Observe(index, status, Countdown(index), fraction, pose);
                }
                failed = false;
                return soft;
            }
            catch (Exception)
            {
                // Failures of forecast geometry or physics cannot affect the
                // authoritative collision query or force a new soft target.
                for (var index = 1; index < ChannelCount; index++)
                    Ineligible(index);
                failed = true;
                return 1f;
            }
        }

        internal void Blend(float goal, float dt, float inward, float outward)
        {
            var duration = goal > Correction ? inward : outward;
            // A regular update can progress by at most a quarter of the
            // remaining difference even after an unusually long frame.
            var fraction = duration <= 0f ? 1f : (float)CameraMath.Clamp(
                CameraMath.Finite(dt) && dt > 0f ? dt / duration : 0f, 0f, 0.25f);
            Correction += (goal - Correction) * fraction;
            if (Math.Abs(goal - Correction) < 0.0001f)
                Correction = goal;
        }

        internal float Apply(float desired, float baseline, OrbitClearanceResult hard) =>
            Math.Min(hard.Distance, Math.Max(hard.ClearStart, Math.Min(baseline, desired - Correction)));

        internal static bool Certified(OrbitClearanceResult hard, float desired, bool visibilityUnknown) =>
            !visibilityUnknown && hard.Limit != OrbitLimit.NoClearPose &&
            hard.Limit != OrbitLimit.PoseQuerySaturated && hard.Limit != OrbitLimit.SweepQuerySaturated &&
            CameraMath.Finite(desired) && desired > 0f && CameraMath.Finite(hard.Distance) &&
            CameraMath.Finite(hard.ClearStart) && hard.ClearStart >= 0f &&
            hard.ClearStart <= hard.Distance && hard.Distance <= desired;

        internal static float Weighted(in OrbitClearanceResult candidate, float distance, float weight, bool unknown) =>
            Certified(candidate, distance, unknown)
                ? 1f - weight * (1f - (float)CameraMath.Clamp(candidate.Distance / distance, 0f, 1f))
                : 1f;

        internal readonly struct Feeler
        {
            internal readonly int Pitch, Yaw, Interval;
            internal readonly float Weight;
            internal Feeler(int pitch, int yaw, float weight, int interval) =>
                (Pitch, Yaw, Weight, Interval) = (pitch, yaw, weight, interval);
        }
    }
}
