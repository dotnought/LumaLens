using System;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class CameraClearance
    {
        private const float MinimumDistance = 0.02f;
        private const float Skin = 0.025f;
        private readonly RaycastHit[] _hits = new RaycastHit[32];
        private readonly Collider[] _overlaps = new Collider[32];
        private readonly Vector3[] _corners = new Vector3[4];
        private readonly Classification[] _classified = new Classification[64];
        private readonly Type? _seeThrough = GameTypes.GameType("SeeThroughCustomDirection");
        private readonly Type? _pawn = GameTypes.GameType("Pawn");
        private readonly Type? _npc = GameTypes.GameType("NPCHealth");
        private readonly int _terrain = LayerMask.NameToLayer("Terrain");
        private float _distance = float.NaN;
        private int _cacheIndex;

        internal int Mask => _terrain >= 0 ? (1 << _terrain) | 1 : 0;

        internal void Reset() => _distance = float.NaN;

        internal void ForgetLevel()
        {
            Reset();
            Array.Clear(_classified, 0, _classified.Length);
        }

        internal float Resolve(Camera camera, Vector3 pivot, Vector3 backward, float desired, Transform? player,
            Transform? target, float dt, float recovery
#if LUMALENS_DEV
            , out ClearanceReport report
#endif
            )
        {
            var radius = NearPlaneRadius(camera, _corners);
            var clearance = desired;
            var start = 0f;
#if LUMALENS_DEV
            Collider? hit = null;
            var hitDistance = float.NaN;
            var reason = "clear";
            var ignored = Blocker.None;
#endif
            var overlaps = Physics.OverlapSphereNonAlloc(pivot, radius, _overlaps, Mask, QueryTriggerInteraction.Ignore);
            if (overlaps == _overlaps.Length)
            {
                clearance = MinimumDistance;
#if LUMALENS_DEV
                reason = "pivot overlap buffer full";
#endif
            }
            else
            {
                for (var i = 0; i < overlaps; i++)
                {
                    var collider = _overlaps[i];
                    var kind = Classify(collider, player, target);
                    if (kind != Blocker.Solid)
                    {
#if LUMALENS_DEV
                        ignored = kind;
#endif
                        continue;
                    }

                    if (TryEscape(collider, pivot, backward, radius, out var escape))
                    {
                        start = Mathf.Max(start, escape);
                        continue;
                    }

                    clearance = MinimumDistance;
#if LUMALENS_DEV
                    hit = collider;
                    reason = "pivot volume overlaps solid geometry";
#endif
                    break;
                }
            }

            if (clearance == desired && start > 0f)
            {
                if (start >= desired || start > radius * 4f ||
                    !IsClear(pivot + backward * start, radius, player, target))
                {
                    clearance = MinimumDistance;
#if LUMALENS_DEV
                    reason = "no verified exit from pivot overlap";
#endif
                }
#if LUMALENS_DEV
                else
                    reason = "convex overlap escaped";
#endif
            }

            if (clearance == desired && desired > MinimumDistance)
            {
                var count = Physics.SphereCastNonAlloc(pivot + backward * start, radius, backward,
                    _hits, desired - start, Mask, QueryTriggerInteraction.Ignore);
                if (count == _hits.Length)
                {
                    clearance = MinimumDistance;
#if LUMALENS_DEV
                    reason = "sweep buffer full";
#endif
                }
                else
                {
                    for (var i = 0; i < count; i++)
                    {
                        var candidate = _hits[i];
                        var kind = Classify(candidate.collider, player, target);
                        if (kind != Blocker.Solid)
                        {
#if LUMALENS_DEV
                            ignored = kind;
#endif
                            continue;
                        }

                        var distance = start + candidate.distance;
                        if (distance >= clearance + Skin)
                            continue;
                        clearance = Mathf.Max(MinimumDistance, distance - Skin);
#if LUMALENS_DEV
                        hit = candidate.collider;
                        hitDistance = distance;
                        reason = "solid";
#endif
                    }
                }
            }

            var effective = CameraMath.RecoverDistance(desired, clearance, _distance, dt, recovery);
            _distance = effective < desired ? effective : float.NaN;
#if LUMALENS_DEV
            report = new ClearanceReport(reason, hit, hitDistance, ignored, Mask, desired, clearance,
                effective, radius, effective < Mathf.Min(desired, clearance));
#endif
            return effective;
        }

        private bool IsClear(Vector3 center, float radius, Transform? player, Transform? target)
        {
            var count = Physics.OverlapSphereNonAlloc(center, radius, _overlaps, Mask, QueryTriggerInteraction.Ignore);
            if (count == _overlaps.Length)
                return false;
            for (var i = 0; i < count; i++)
                if (Classify(_overlaps[i], player, target) == Blocker.Solid)
                    return false;
            return true;
        }

        private static bool TryEscape(Collider collider, Vector3 pivot, Vector3 backward, float radius, out float escape)
        {
            escape = 0f;
            if (!(collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider ||
                (collider is MeshCollider mesh && mesh.convex)))
                return false;

            // For a convex collider the closest point defines a supporting plane.
            // A center outside the collider can move away from that plane safely.
            var separation = pivot - collider.ClosestPoint(pivot);
            var distance = separation.magnitude;
            if (distance < 0.001f)
                return false;
            var departing = Vector3.Dot(separation / distance, backward);
            if (departing <= 0.001f)
                return false;
            escape = Mathf.Max(Skin, (radius + Skin - distance) / departing);
            return true;
        }

        internal static float NearPlaneRadius(Camera camera, Vector3[] corners)
        {
            // Enclose all four near-plane corners, including the actual aspect and
            // any asymmetric projection. The swept sphere covers the camera center too.
            camera.CalculateFrustumCorners(new Rect(0f, 0f, 1f, 1f), camera.nearClipPlane,
                Camera.MonoOrStereoscopicEye.Mono, corners);
            var squared = 0f;
            foreach (var corner in corners)
                squared = Mathf.Max(squared, corner.sqrMagnitude);
            return Mathf.Sqrt(squared) + Skin;
        }

        internal bool Ignore(Collider collider, Transform? player, Transform? target) =>
            Classify(collider, player, target) != Blocker.Solid;

        private Blocker Classify(Collider? collider, Transform? player, Transform? target)
        {
            if (collider == null)
                return Blocker.None;
            var transform = collider.transform;
            if ((player != null && (transform == player || transform.IsChildOf(player))) ||
                (target != null && (transform == target || transform.IsChildOf(target))))
                return Blocker.Subject;

            var layer = collider.gameObject.layer;
            if (layer == _terrain)
                return Blocker.Solid;

            var now = Time.unscaledTime;
            foreach (var cached in _classified)
                if (ReferenceEquals(cached.Collider, collider) && cached.Layer == layer && now < cached.Until)
                    return cached.Kind;

            var kind = Inspect(collider);
            _classified[_cacheIndex] = new Classification(collider, layer, now + 2f, kind);
            _cacheIndex = (_cacheIndex + 1) % _classified.Length;
            return kind;
        }

        private Blocker Inspect(Collider collider)
        {
            if ((_pawn != null && collider.GetComponentInParent(_pawn) != null) ||
                (_npc != null && collider.GetComponentInParent(_npc) != null))
                return Blocker.Actor;
            // Native see-through metadata lives on the renderer; require the exact
            // same mesh so a marker cannot exempt a separate wall or trunk collider.
            if (_seeThrough != null && collider is MeshCollider mesh && mesh.sharedMesh != null &&
                collider.GetComponent(_seeThrough) != null &&
                collider.GetComponent<MeshFilter>() is MeshFilter filter && filter.sharedMesh == mesh.sharedMesh)
                return Blocker.SeeThrough;
            return Blocker.Solid;
        }

        internal enum Blocker { None, Solid, Subject, Actor, SeeThrough }

        private readonly struct Classification
        {
            internal readonly Collider Collider;
            internal readonly int Layer;
            internal readonly float Until;
            internal readonly Blocker Kind;

            internal Classification(Collider collider, int layer, float until, Blocker kind)
            {
                Collider = collider;
                Layer = layer;
                Until = until;
                Kind = kind;
            }
        }
    }

#if LUMALENS_DEV
    internal readonly struct ClearanceReport
    {
        internal readonly bool Blocked;
        internal readonly string Reason;
        internal readonly Collider? Collider;
        internal readonly float HitDistance;
        internal readonly CameraClearance.Blocker Ignored;
        internal readonly int Mask;
        internal readonly float Desired;
        internal readonly float Safe;
        internal readonly float Effective;
        internal readonly float Radius;
        internal readonly bool Recovering;

        internal ClearanceReport(string reason, Collider? collider, float hitDistance, CameraClearance.Blocker ignored, int mask,
            float desired, float safe, float effective, float radius, bool recovering)
        {
            Blocked = safe < desired;
            Reason = reason;
            Collider = collider;
            HitDistance = hitDistance;
            Ignored = ignored;
            Mask = mask;
            Desired = desired;
            Safe = safe;
            Effective = effective;
            Radius = radius;
            Recovering = recovering;
        }
    }
#endif
}
