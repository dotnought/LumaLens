using System;
using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal sealed class CameraClearance
    {
        private const float MinimumDistance = 0.02f;
        private const float PlaneHalfDepth = 0.006f;
        private const float ContactSkin = 0.006f;
        private readonly RaycastHit[] _hits = new RaycastHit[32];
        private readonly Collider[] _overlaps = new Collider[32];
        private readonly Vector3[] _corners = new Vector3[4];
        private readonly Classification[] _classified = new Classification[128];
        private readonly Classification[] _transitionClassified = new Classification[64];
        private Func<object?, Renderer>? _fadeRenderer;
        private bool _fadeLookup;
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
            Array.Clear(_transitionClassified, 0, _transitionClassified.Length);
        }

        internal float Resolve(Camera camera, Vector3 pivot, Vector3 backward, float desired, Transform? player,
            Transform? target, float dt, float recovery
#if LUMALENS_DEV
            , out ClearanceReport report
#endif
            )
        {
            var rotation = camera.transform.rotation;
            camera.CalculateFrustumCorners(new Rect(0f, 0f, 1f, 1f), camera.nearClipPlane,
                Camera.MonoOrStereoscopicEye.Mono, _corners);
            var min = _corners[0];
            var max = min;
            for (var i = 1; i < _corners.Length; i++)
            {
                min = Vector3.Min(min, _corners[i]);
                max = Vector3.Max(max, _corners[i]);
            }
            // The near plane is ahead of the eye. Sweep its actual rectangle from
            // the focus plane, keeping its lateral projection shift.
            var localCenter = (min + max) * 0.5f;
            var near = localCenter.z;
            var start = Mathf.Min(near, desired);
            var extent = (max - min) * 0.5f;
            extent.z += PlaneHalfDepth;
            var center = pivot + rotation * localCenter + backward * start;
            var contact = default(RaycastHit);
            var contactDistance = float.NaN;
            var probeStart = center;
            var probeLength = 0f;
            var reason = "clear";
            Collider? initial = null;
            var ignoredCollider = (Collider?)null;
            var ignored = Blocker.None;

            // A thin eye path prevents placing the camera itself inside a wall
            // even when that wall would be between the eye and the near plane.
            var clearance = Trace(pivot, backward, desired, default, rotation, player, target,
                0f, ref contact, ref contactDistance, ref ignored, ref ignoredCollider, ref reason);

            if (clearance >= start)
            {
                var exit = InitialExit(center, extent, rotation, backward, player, target, out initial);
                if (exit < 0f || start + exit > clearance ||
                    (exit > 0f && !IsClear(center + backward * exit, extent, rotation, player, target)))
                {
                    // The eye ray has remained reachable up to this point. Stay
                    // at or inside the first unresolved slab pose, not across it.
                    clearance = Mathf.Min(clearance, Mathf.Max(MinimumDistance, start - ContactSkin));
                    reason = "unresolved initial near-plane overlap";
                }
                else
                {
                    if (exit > 0f && reason == "clear")
                        reason = "initial overlap exited";
                    probeStart = center + backward * exit;
                    probeLength = clearance - start - exit;
                    var travel = Trace(probeStart, backward, probeLength,
                        extent, rotation, player, target, start + exit, ref contact, ref contactDistance,
                        ref ignored, ref ignoredCollider, ref reason);
                    clearance = Mathf.Min(clearance, start + exit + travel);
                }
            }

            var effective = CameraMath.RecoverDistance(desired, clearance, _distance, dt, recovery);
            _distance = effective < desired ? effective : float.NaN;
#if LUMALENS_DEV
            report = new ClearanceReport(reason, contact.collider ?? initial, contact.point, contact.normal,
                contactDistance, ignored, ignoredCollider, Mask, desired, clearance, effective, center, probeStart, probeLength,
                extent, rotation, near, effective < Mathf.Min(desired, clearance));
#endif
            return effective;
        }

        private float Trace(Vector3 center, Vector3 direction, float length, Vector3 extent, Quaternion rotation,
            Transform? player, Transform? target, float orbitOffset, ref RaycastHit contact, ref float contactDistance,
            ref Blocker ignored, ref Collider? ignoredCollider, ref string reason)
        {
            if (length <= 0f)
                return 0f;
            var eye = extent == Vector3.zero;
            if (eye)
            {
                var overlaps = Physics.OverlapSphereNonAlloc(center, ContactSkin, _overlaps, Mask, QueryTriggerInteraction.Ignore);
                if (overlaps == _overlaps.Length)
                {
                    reason = "eye origin buffer full";
                    return MinimumDistance;
                }
                for (var i = 0; i < overlaps; i++)
                {
                    var collider = _overlaps[i];
                    if (Classify(collider, player, target) != Blocker.Solid)
                        continue;
                    var offset = center - ClosestEnvelopePoint(collider, center);
                    if (offset.sqrMagnitude < 0.000001f || Vector3.Dot(offset, direction) <= 0f)
                    {
                        reason = "eye origin overlaps solid";
                        return MinimumDistance;
                    }
                }
            }
            var count = eye ? Physics.RaycastNonAlloc(center, direction, _hits, length, Mask, QueryTriggerInteraction.Ignore) :
                Physics.BoxCastNonAlloc(center, extent, direction, _hits, rotation, length, Mask, QueryTriggerInteraction.Ignore);
            if (count == _hits.Length)
            {
                reason = eye ? "eye ray buffer full" : "near-plane cast buffer full";
                return eye ? MinimumDistance : 0f;
            }

            var nearest = length;
            for (var i = 0; i < count; i++)
            {
                var hit = _hits[i];
                var kind = Classify(hit.collider, player, target);
                if (kind != Blocker.Solid)
                {
                    ignored = kind;
                    ignoredCollider = hit.collider;
                    continue;
                }
                if (hit.distance >= nearest)
                    continue;
                nearest = hit.distance;
                contact = hit;
                contactDistance = orbitOffset + hit.distance;
                reason = eye ? "solid on eye ray" : "solid at near plane";
            }
            return nearest < length ? Mathf.Max(eye ? MinimumDistance : 0f, nearest - ContactSkin) : length;
        }

        private float InitialExit(Vector3 center, Vector3 extent, Quaternion rotation, Vector3 direction,
            Transform? player, Transform? target, out Collider? obstruction)
        {
            obstruction = null;
            var count = Physics.OverlapBoxNonAlloc(center, extent, _overlaps, rotation, Mask, QueryTriggerInteraction.Ignore);
            if (count == _overlaps.Length)
                return -1f;
            var exit = 0f;
            for (var i = 0; i < count; i++)
            {
                var collider = _overlaps[i];
                if (Classify(collider, player, target) != Blocker.Solid)
                    continue;
                obstruction = collider;
                var separation = center - ClosestEnvelopePoint(collider, center);
                var distance = separation.magnitude;
                if (distance < 0.001f)
                    return -1f;
                var normal = separation / distance;
                var departing = Vector3.Dot(normal, direction);
                if (departing <= 0.001f)
                    return -1f;
                var axis = Quaternion.Inverse(rotation) * normal;
                var support = Mathf.Abs(axis.x) * extent.x + Mathf.Abs(axis.y) * extent.y + Mathf.Abs(axis.z) * extent.z;
                exit = Mathf.Max(exit, Mathf.Max(ContactSkin, (support + ContactSkin - distance) / departing));
            }
            return exit;
        }

        private static Vector3 ClosestEnvelopePoint(Collider collider, Vector3 point) =>
            collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider ||
            (collider is MeshCollider mesh && mesh.convex) ? collider.ClosestPoint(point) : collider.bounds.ClosestPoint(point);

        private bool IsClear(Vector3 center, Vector3 extent, Quaternion rotation, Transform? player, Transform? target)
        {
            var count = Physics.OverlapBoxNonAlloc(center, extent, _overlaps, rotation, Mask, QueryTriggerInteraction.Ignore);
            if (count == _overlaps.Length)
                return false;
            for (var i = 0; i < count; i++)
                if (Classify(_overlaps[i], player, target) == Blocker.Solid)
                    return false;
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
            return Mathf.Sqrt(squared) + 0.025f; // Preserve the validated activity transition volume.
        }

        internal bool Ignore(Collider collider, Transform? player, Transform? target) =>
            Classify(collider, player, target, transition: true) != Blocker.Solid;

        private Blocker Classify(Collider? collider, Transform? player, Transform? target, bool transition = false)
        {
            if (collider == null)
                return Blocker.None;
            var transform = collider.transform;
            if ((player != null && (transform == player || transform.IsChildOf(player))) ||
                (target != null && (transform == target || transform.IsChildOf(target))))
                return Blocker.Subject;

            var layer = collider.gameObject.layer;
            if (transition && layer == _terrain)
                return Blocker.Solid;

            var now = Time.unscaledTime;
            var cache = transition ? _transitionClassified : _classified;
            foreach (var cached in cache)
                if (ReferenceEquals(cached.Collider, collider) && cached.Layer == layer && now < cached.Until)
                    return cached.Kind;

            var kind = Inspect(collider, transition);
            cache[_cacheIndex++ & (cache.Length - 1)] = new Classification(collider, layer, now + 4f, kind);
            return kind;
        }

        private Blocker Inspect(Collider collider, bool transition)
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
            if (!transition && _seeThrough != null)
            {
                if (!_fadeLookup)
                {
                    _fadeLookup = true;
                    if (MemberAccess.Field(_seeThrough, "_renderer", typeof(Renderer)) is System.Reflection.FieldInfo field)
                        _fadeRenderer = MemberAccess.Read<Renderer>(field);
                }
                var marker = collider.GetComponentInParent(_seeThrough);
                if (marker != null && _fadeRenderer?.Invoke(marker) is Renderer renderer && renderer != null && renderer.enabled)
                {
                    var node = collider.transform;
                    var bounds = renderer.bounds;
                    bounds.Expand(0.06f); // Allow small differences between render and proxy bounds.
                    var collisionBounds = collider.bounds;
                    if ((node == renderer.transform || node.IsChildOf(renderer.transform)) &&
                        bounds.Contains(collisionBounds.min) && bounds.Contains(collisionBounds.max))
                        return Blocker.SeeThrough;
                }
            }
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
        internal readonly Vector3 Point;
        internal readonly Vector3 Normal;
        internal readonly float HitDistance;
        internal readonly CameraClearance.Blocker Ignored;
        internal readonly Collider? IgnoredCollider;
        internal readonly int Mask;
        internal readonly float Desired;
        internal readonly float Safe;
        internal readonly float Effective;
        internal readonly Vector3 Center;
        internal readonly Vector3 ProbeStart;
        internal readonly float ProbeLength;
        internal readonly Vector3 Extent;
        internal readonly Quaternion Rotation;
        internal readonly float Near;
        internal readonly bool Recovering;

        internal ClearanceReport(string reason, Collider? collider, Vector3 point, Vector3 normal, float hitDistance,
            CameraClearance.Blocker ignored, Collider? ignoredCollider, int mask, float desired, float safe,
            float effective, Vector3 center, Vector3 probeStart, float probeLength, Vector3 extent,
            Quaternion rotation, float near, bool recovering)
        {
            Blocked = safe < desired;
            Reason = reason;
            Collider = collider;
            Point = point;
            Normal = normal;
            HitDistance = hitDistance;
            Ignored = ignored;
            IgnoredCollider = ignoredCollider;
            Mask = mask;
            Desired = desired;
            Safe = safe;
            Effective = effective;
            Center = center;
            ProbeStart = probeStart;
            ProbeLength = probeLength;
            Extent = extent;
            Rotation = rotation;
            Near = near;
            Recovering = recovering;
        }
    }
#endif
}
