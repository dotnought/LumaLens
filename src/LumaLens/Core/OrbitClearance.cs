using System;

namespace LumaLens.Core
{
    internal enum OrbitPose { Clear, Occupied, Unknown }
    internal enum OrbitLimit { Clear, SweptContact, EndOverlap, Visibility, NoClearPose, PoseQuerySaturated, SweepQuerySaturated }

    internal readonly struct OrbitClearanceResult
    {
        internal readonly float Distance;
        internal readonly float ClearStart;
        internal readonly OrbitLimit Limit;

        internal OrbitClearanceResult(float distance, float clearStart, OrbitLimit limit)
        {
            Distance = distance;
            ClearStart = clearStart;
            Limit = limit;
        }
    }

    internal interface IOrbitCollision
    {
        OrbitPose Pose(float distance);
        // Returns the maximum usable distance after a sweep starting at a clear pose.
        float Sweep(float start, float end);
    }

    internal static class OrbitClearance
    {
        internal static OrbitClearanceResult Solve<T>(ref T collision, float start, float requested, float visibilityLimit)
            where T : struct, IOrbitCollision
        {
            var end = Math.Min(requested, visibilityLimit);
            // Visibility can prove an obstruction even closer than a usable near plane.
            if (end < start)
                return new OrbitClearanceResult(end, float.NaN, OrbitLimit.Visibility);

            var pose = collision.Pose(start);
            var occupied = start;
            var step = 0.025f;
            // Find the beginning of a clear interval. No surface normal, depth, or
            // clear focus pose is required; a corner may be the only contact.
            while (pose == OrbitPose.Occupied && start < end)
            {
                occupied = start;
                start = Math.Min(end, start + step);
                pose = collision.Pose(start);
                step = Math.Min(0.35f, step * 2f);
            }

            // A failed query or a wholly occupied interval does not establish an
            // obstruction distance. Use the independently measured visibility bound.
            if (pose != OrbitPose.Clear)
                return new OrbitClearanceResult(end, float.NaN,
                    pose == OrbitPose.Unknown ? OrbitLimit.PoseQuerySaturated : OrbitLimit.NoClearPose);

            if (occupied < start)
            {
                var boundary = FindBoundary(ref collision, start, occupied);
                // Keep a small gap from the last contact rather than asking the
                // continuous sweep to start exactly at a shape-query boundary.
                var margin = Math.Min(start, boundary + 0.012f);
                if (collision.Pose(margin) == OrbitPose.Clear)
                    start = margin;
            }

            var safe = collision.Sweep(start, end);
            if (float.IsNaN(safe))
                return new OrbitClearanceResult(collision.Pose(end) == OrbitPose.Clear ? end : start,
                    start, OrbitLimit.SweepQuerySaturated);
            if (safe > start && collision.Pose(safe) != OrbitPose.Clear)
                return new OrbitClearanceResult(FindBoundary(ref collision, start, safe), start, OrbitLimit.EndOverlap);
            return new OrbitClearanceResult(safe, start, safe < end ? OrbitLimit.SweptContact :
                end < requested ? OrbitLimit.Visibility : OrbitLimit.Clear);
        }

        // Keep the clear side of a local bracket, whether entering or leaving it.
        private static float FindBoundary<T>(ref T collision, float clear, float occupied)
            where T : struct, IOrbitCollision
        {
            for (var i = 0; i < 8 && Math.Abs(clear - occupied) > 0.002f; i++)
            {
                var middle = (clear + occupied) * 0.5f;
                if (collision.Pose(middle) == OrbitPose.Clear)
                    clear = middle;
                else
                    occupied = middle;
            }
            return clear;
        }
    }
}
