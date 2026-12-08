using System;

namespace LumaLens.Core
{
    internal enum FeelerStatus { Skipped, Miss, Ignored, Unknown, Hit }

    internal sealed class LyraPrediction
    {
        // Channel zero is scheduled separately as the authoritative hard solver.
        private static readonly Feeler[] Channels =
        {
            new Feeler(0, 0, 1f, 1f, 0),
            new Feeler(0, 16, 0.75f, 0.75f, 3),
            new Feeler(0, -16, 0.75f, 0.75f, 3),
            new Feeler(0, 32, 0.50f, 0.50f, 5),
            new Feeler(0, -32, 0.50f, 0.50f, 5),
            new Feeler(20, 0, 1f, 1f, 4),
            new Feeler(-20, 0, 0.50f, 0.50f, 4)
        };

        private readonly int[] _countdowns = new int[Channels.Length];
        private int _frame = -1;

        internal static int ChannelCount => Channels.Length;
        internal static Feeler Channel(int index) => Channels[index];
        internal float AppliedFraction { get; private set; } = float.NaN;

        internal void Reset()
        {
            if (_frame != -1)
                Array.Clear(_countdowns, 0, _countdowns.Length);
            AppliedFraction = float.NaN;
        }

        internal void Invalidate(int frame)
        {
            Reset();
            _frame = frame;
        }

        internal bool BeginFrame(int frame)
        {
            if (_frame == frame)
                return false;
            _frame = frame;
            return true;
        }

        internal bool TraceDue(int index)
        {
            if (_countdowns[index] > 0)
            {
                _countdowns[index]--;
                return false;
            }

            _countdowns[index] = Channels[index].Interval;
            return true;
        }

        internal void AcceptHit(int index) => _countdowns[index] = 0;
        internal int Countdown(int index) => _countdowns[index];

        internal float Apply(float fraction, float desired, float hard, float clearStart)
        {
            var distance = Math.Min(hard, Math.Max(clearStart, fraction * desired));
            AppliedFraction = distance / desired;
            return distance;
        }

        internal static bool Certified(OrbitClearanceResult hard, float desired, bool visibilityUnknown) =>
            !visibilityUnknown && hard.Limit != OrbitLimit.NoClearPose &&
            hard.Limit != OrbitLimit.PoseQuerySaturated && hard.Limit != OrbitLimit.SweepQuerySaturated &&
            CameraMath.Finite(desired) && desired > 0f && CameraMath.Finite(hard.Distance) &&
            CameraMath.Finite(hard.ClearStart) && hard.ClearStart >= 0f &&
            hard.ClearStart <= hard.Distance && hard.Distance <= desired;

        internal static float HitFraction(float distance, float length, float pushOut) => (distance - pushOut) / length;

        internal struct RayHits
        {
            private bool _ignored;
            private bool _unknown;
            internal int Nearest { get; private set; }
            internal float Distance { get; private set; }
            internal FeelerStatus Status => _unknown ? FeelerStatus.Unknown : Nearest >= 0 ? FeelerStatus.Hit :
                _ignored ? FeelerStatus.Ignored : FeelerStatus.Miss;

            internal RayHits(float length)
            {
                Nearest = -1;
                Distance = length;
                _ignored = _unknown = false;
            }

            internal void Observe(int index, bool solid, float distance, float outward, float margin)
            {
                if (!solid)
                    _ignored = true;
                else if (!CameraMath.Finite(distance) || distance <= 1e-5f)
                    _unknown = true;
                else if (distance < Distance && (distance > margin || outward <= 0f))
                    (Nearest, Distance) = (index, distance);
            }
        }

        internal static float AnchorParameter(float axisAimDot, float offsetAimDot, float offsetAxisDot, float segment)
        {
            var denominator = 1f - axisAimDot * axisAimDot;
            var closest = denominator > 1e-5f
                ? (offsetAimDot * axisAimDot - offsetAxisDot) / denominator
                : -offsetAxisDot;
            return (float)CameraMath.Clamp(closest, -segment, segment);
        }

        internal readonly struct Feeler
        {
            internal readonly int Pitch;
            internal readonly int Yaw;
            internal readonly float WorldWeight;
            internal readonly float PawnWeight;
            internal readonly int Interval;
            internal readonly float Forward;
            internal readonly float Right;
            internal readonly float Up;

            internal Feeler(int pitch, int yaw, float worldWeight, float pawnWeight, int interval)
            {
                (Pitch, Yaw, WorldWeight, PawnWeight, Interval) = (pitch, yaw, worldWeight, pawnWeight, interval);
                var yawRadians = yaw * Math.PI / 180d;
                var pitchRadians = pitch * Math.PI / 180d;
                var cosineYaw = Math.Cos(yawRadians);
                // Yaw about local up, followed by pitch about the original right.
                Forward = (float)(cosineYaw * Math.Cos(pitchRadians));
                Right = (float)Math.Sin(yawRadians);
                Up = (float)(-cosineYaw * Math.Sin(pitchRadians));
            }
        }

        internal struct Frame
        {
            private readonly float _prior;
            private readonly float _hard;
            internal float Aggregate { get; private set; }
            internal float Soft { get; private set; }

            internal Frame(float prior, float hard)
            {
                _prior = prior;
                _hard = hard;
                Aggregate = Math.Min(1f, hard);
                Soft = prior;
            }

            internal void Observe(float candidate)
            {
                Aggregate = Math.Min(Aggregate, candidate);
                Soft = Aggregate;
            }

            internal float Blend(float dt, float inward, float outward, bool reset = false)
            {
                var result = _prior;
                if (reset)
                    result = Aggregate;
                else if (_prior < Aggregate)
                    result = Interpolate(_prior, Aggregate, dt, outward);
                else if (_prior > _hard)
                    result = _hard;
                else if (_prior > Soft)
                    result = Interpolate(_prior, Soft, dt, inward);
                return (float)CameraMath.Clamp(result, 0f, 1f);
            }

            private static float Interpolate(float from, float to, float dt, float duration)
            {
                var progress = duration <= 0f ? 1f : (float)CameraMath.Clamp(
                    CameraMath.Finite(dt) ? dt / duration : 0f, 0f, 1f);
                return from + (to - from) * progress;
            }
        }
    }
}
