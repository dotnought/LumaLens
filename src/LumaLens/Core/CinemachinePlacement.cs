namespace LumaLens.Core
{
    internal enum MovementClearance { NoPreviousPose, Clear, Blocked, Uncertain }
    internal enum PhysicalFallback { None, EndpointOccupied, EndpointUnknown, MovementBlocked, MovementUnknown, StageFailure }

    internal interface ICinemachinePlacementQueries : ICinemachineQueries
    {
        OrbitPose Endpoint(float distance);
        MovementClearance Movement(float distance);
        bool TryLegacy(float requested, out float distance);
    }

    internal struct CinemachinePlacementResult
    {
        internal float VisualTarget, VisualDistance, OcclusionStart, PhysicalTarget, RecoveredDistance, Distance;
        internal int Candidates;
        internal bool VisibilityUnknown, CandidatesUnknown, Overlap, ImmediatePhysicalCorrection, CameraCut;
        internal OrbitPose Endpoint;
        internal MovementClearance Movement;
        internal PhysicalFallback Fallback;
    }

    internal sealed class CinemachinePlacement
    {
        private readonly CinemachineCollision.CandidateOrder _order = new CinemachineCollision.CandidateOrder();
        private CinemachineCollision.Deoccluder _visual;
        private CinemachineCollision.Decollider _physical;
        private int _frame = -1;

        internal void Reset()
        {
            _frame = -1;
            _visual = default;
            _physical = default;
        }

        internal CinemachinePlacementResult Resolve<T>(ref T queries, float intended, float radius, int frame,
            float now, float delta, float occlusionTime, float smoothing, float inward, float outward)
            where T : struct, ICinemachinePlacementQueries
        {
            var advance = _frame != frame;
            var elapsed = _frame < 0 || !CameraMath.Finite(delta) ? -1f : delta;
            _frame = frame;

            var result = new CinemachinePlacementResult();
            result.VisualTarget = CinemachineCollision.PullCameraInFrontOfNearestObstacle(
                ref queries, intended, out result.VisibilityUnknown);
            result.VisualDistance = advance && !result.VisibilityUnknown
                ? _visual.Step(intended, result.VisualTarget, now, elapsed, occlusionTime, smoothing, inward, outward)
                : intended + _visual.PreviousDisplacement;
            result.VisualDistance = ClampDistance(result.VisualDistance, intended);
            result.OcclusionStart = _visual.OcclusionStartTime;

            result.PhysicalTarget = _order.DecollideCamera(ref queries, result.VisualDistance, radius,
                out result.Candidates, out result.CandidatesUnknown, out result.Overlap);
            result.RecoveredDistance = advance
                ? _physical.ApplySmoothingAndDamping(result.PhysicalTarget - result.VisualDistance,
                    result.VisualDistance, radius, now, elapsed, smoothing, outward)
                : System.Math.Min(result.PhysicalTarget,
                    result.VisualDistance + _physical.PreviousDecollisionDisplacement);

            Validate(ref queries, intended, ClampDistance(result.RecoveredDistance, intended), ref result);
            result.ImmediatePhysicalCorrection = result.PhysicalTarget < result.VisualDistance ||
                result.Distance < result.RecoveredDistance;
            return result;
        }

        internal static CinemachinePlacementResult RecoverFromFailure<T>(ref T queries, float intended)
            where T : struct, ICinemachinePlacementQueries
        {
            var result = new CinemachinePlacementResult
            {
                VisualTarget = intended, VisualDistance = intended, PhysicalTarget = intended,
                RecoveredDistance = intended, Fallback = PhysicalFallback.StageFailure
            };
            Validate(ref queries, intended, intended, ref result);
            result.ImmediatePhysicalCorrection = result.Distance < intended;
            return result;
        }

        private static float ClampDistance(float distance, float intended) =>
            System.Math.Max(0.01f, System.Math.Min(distance, intended));

        private static void Validate<T>(ref T queries, float intended, float proposed, ref CinemachinePlacementResult result)
            where T : struct, ICinemachinePlacementQueries
        {
            var pose = queries.Endpoint(proposed);
            var movement = pose == OrbitPose.Clear ? queries.Movement(proposed) : MovementClearance.NoPreviousPose;
            result.Distance = proposed;
            result.Endpoint = pose;
            result.Movement = movement;
            if (result.Fallback == PhysicalFallback.None)
            {
                if (pose == OrbitPose.Clear && movement != MovementClearance.Blocked &&
                    movement != MovementClearance.Uncertain)
                    return;
                result.Fallback = pose == OrbitPose.Occupied ? PhysicalFallback.EndpointOccupied :
                    pose == OrbitPose.Unknown ? PhysicalFallback.EndpointUnknown :
                    movement == MovementClearance.Blocked ? PhysicalFallback.MovementBlocked : PhysicalFallback.MovementUnknown;
            }

            // Legacy is an emergency candidate, not the final constraint on clear new-mode poses.
            if (queries.TryLegacy(proposed, out var fallback) && queries.Endpoint(fallback) == OrbitPose.Clear)
            {
                result.Distance = fallback;
                result.Endpoint = OrbitPose.Clear;
                result.Movement = queries.Movement(fallback);
                result.CameraCut = result.Movement == MovementClearance.Blocked ||
                    result.Movement == MovementClearance.Uncertain;
                return;
            }

            if (pose == OrbitPose.Clear)
                result.CameraCut = movement == MovementClearance.Blocked || movement == MovementClearance.Uncertain;
            else if (proposed != intended && queries.Endpoint(intended) == OrbitPose.Clear)
            {
                result.Distance = intended;
                result.Endpoint = OrbitPose.Clear;
                result.Movement = queries.Movement(intended);
                result.CameraCut = true;
            }
            // With no certified endpoint the report remains occupied or unknown.
        }
    }
}
