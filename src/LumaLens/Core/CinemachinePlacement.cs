namespace LumaLens.Core
{
    internal struct CinemachinePlacementResult
    {
        internal float VisualTarget, VisualDistance, OcclusionStart, PhysicalTarget, Distance;
        internal int Candidates;
        internal bool VisibilityUnknown, CandidatesUnknown, Overlap;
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
            where T : struct, ICinemachineQueries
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
            result.OcclusionStart = _visual.OcclusionStartTime;

            result.PhysicalTarget = _order.DecollideCamera(ref queries, result.VisualDistance, radius,
                out result.Candidates, out result.CandidatesUnknown, out result.Overlap);
            result.Distance = advance
                ? _physical.ApplySmoothingAndDamping(result.PhysicalTarget - result.VisualDistance,
                    result.VisualDistance, radius, now, elapsed, smoothing, outward)
                : System.Math.Min(result.PhysicalTarget,
                    result.VisualDistance + _physical.PreviousDecollisionDisplacement);
            return result;
        }
    }
}
