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
        private const float EyeDepartureProbe = 0.024f;
        private const float PlaneDepartureLimit = 0.60f;
        private readonly RaycastHit[] _hits = new RaycastHit[32];
        private readonly Collider[] _overlaps = new Collider[32];
        private readonly Collider[] _departures = new Collider[32];
        private readonly float[] _departureDistances = new float[32];
        private BoxCollider? _penetrationBox;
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
            Array.Clear(_departures, 0, _departures.Length);
        }

        internal void Dispose()
        {
            if (_penetrationBox != null)
                UnityEngine.Object.Destroy(_penetrationBox.gameObject);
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
            Collider? eyeOverlap = null;
            Collider? planeOverlap = null;
            var ignoredCollider = (Collider?)null;
            var ignored = Blocker.None;
            var recoveryFloor = 0f;
            var departureLength = 0f;

            var clearance = desired;
            var eyeCount = Physics.OverlapSphereNonAlloc(pivot, ContactSkin, _overlaps, Mask, QueryTriggerInteraction.Ignore);
            if (eyeCount == _overlaps.Length)
            {
                reason = "eye origin buffer full";
                clearance = MinimumDistance;
            }
            else
            {
                for (var i = 0; i < eyeCount; i++)
                {
                    var collider = _overlaps[i];
                    if (Classify(collider, player, target) != Blocker.Solid)
                        continue;
                    eyeOverlap = collider;
                    var surface = collider.Raycast(new Ray(pivot + backward * EyeDepartureProbe, -backward),
                        out var hit, EyeDepartureProbe + ContactSkin);
                    // A ray originating inside a collider will not report its exit.
                    // Only accept the reverse hit when it describes a nearby,
                    // outward-facing surface of this same collider.
                    if (!surface || hit.distance < EyeDepartureProbe - ContactSkin ||
                        Vector3.Dot(hit.normal, backward) <= 0.001f)
                    {
                        if (surface)
                            contact = hit;
                        reason = "eye initial overlap has no outward surface";
                        clearance = MinimumDistance;
                        break;
                    }
                }
            }

            if (reason == "clear")
                clearance = Trace(pivot, backward, desired, default, rotation, player, target,
                    0f, ref contact, ref contactDistance, ref ignored, ref ignoredCollider, ref reason);

            if (clearance >= start)
            {
                var exit = InitialExit(center, extent, rotation, backward, clearance - start,
                    player, target, out planeOverlap, out var failure, out var departureHit, out departureLength);
                if (exit < 0f)
                {
                    clearance = Mathf.Min(clearance, Mathf.Max(MinimumDistance, start - ContactSkin));
                    reason = failure;
                    contact = departureHit;
                    contactDistance = float.NaN; // A rejected reverse probe is not an orbit distance.
                }
                else
                {
                    if (exit > 0f)
                    {
                        recoveryFloor = start + exit;
                        if (reason == "clear")
                            reason = "initial near-plane overlap exited";
                    }
                    probeStart = center + backward * exit;
                    probeLength = clearance - start - exit;
                    var travel = Trace(probeStart, backward, probeLength,
                        extent, rotation, player, target, start + exit, ref contact, ref contactDistance,
                        ref ignored, ref ignoredCollider, ref reason);
                    clearance = Mathf.Min(clearance, start + exit + travel);
                }
            }

            var effective = Mathf.Max(Mathf.Min(clearance, recoveryFloor),
                CameraMath.RecoverDistance(desired, clearance, _distance, dt, recovery));
            _distance = effective < desired ? effective : float.NaN;
#if LUMALENS_DEV
            report = new ClearanceReport(reason, contact.collider ?? planeOverlap ?? eyeOverlap, contact.point, contact.normal,
                contactDistance, ignored, ignoredCollider, Mask, desired, clearance, effective, center, probeStart, probeLength,
                extent, rotation, near, effective < Mathf.Min(desired, clearance), eyeOverlap, planeOverlap, recoveryFloor,
                departureLength);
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
            float available, Transform? player, Transform? target, out Collider? obstruction, out string failure,
            out RaycastHit contact, out float departureLength)
        {
            obstruction = null;
            contact = default;
            departureLength = 0f;
            failure = "near-plane origin buffer full";
            var count = Physics.OverlapBoxNonAlloc(center, extent, _overlaps, rotation, Mask, QueryTriggerInteraction.Ignore);
            if (count == _overlaps.Length)
                return -1f;
            var exit = 0f;
            var departures = 0;
            for (var i = 0; i < count; i++)
            {
                var collider = _overlaps[i];
                if (Classify(collider, player, target) != Blocker.Solid)
                    continue;
                obstruction = collider;
                if (!TryDeparture(collider, center, extent, rotation, direction, out var distance))
                {
                    failure = "near-plane initial overlap has no outward separation";
                    return -1f;
                }

                exit = Mathf.Max(exit, distance);
                departureLength = exit;
                _departures[departures] = collider;
                _departureDistances[departures++] = distance;
            }
            if (departures == 0)
                return 0f;

            failure = "near-plane separating distance exceeds reachable path";
            if (exit > Mathf.Min(available, PlaneDepartureLimit))
                return -1f;

            // Test the whole departure segment for forward contacts. Only
            // zero-distance reports from the verified initial overlaps are allowed.
            var hits = Physics.BoxCastNonAlloc(center, extent, direction, _hits, rotation, exit, Mask, QueryTriggerInteraction.Ignore);
            failure = "near-plane departure path obstructed";
            if (hits == _hits.Length)
                return -1f;
            for (var i = 0; i < hits; i++)
            {
                var hit = _hits[i];
                if (Classify(hit.collider, player, target) != Blocker.Solid ||
                    (hit.distance <= 0.0001f && Array.IndexOf(_departures, hit.collider, 0, departures) >= 0))
                    continue;
                obstruction = hit.collider;
                contact = hit;
                return -1f;
            }

            var end = center + direction * exit;
            count = Physics.OverlapBoxNonAlloc(end, extent, _overlaps, rotation, Mask, QueryTriggerInteraction.Ignore);
            failure = "near-plane departure endpoint still overlaps";
            if (count == _overlaps.Length)
                return -1f;
            for (var i = 0; i < count; i++)
            {
                if (Classify(_overlaps[i], player, target) == Blocker.Solid)
                {
                    obstruction = _overlaps[i];
                    return -1f;
                }
            }

            // Check the segment from its clear end as well. In particular a
            // concave mesh can contribute a second face hidden by its initial
            // penetration in the forward cast. That face must not lie beyond
            // the distance predicted by the initial separation.
            hits = Physics.BoxCastNonAlloc(end, extent, -direction, _hits, rotation, exit, Mask, QueryTriggerInteraction.Ignore);
            failure = "near-plane reverse departure found an intervening surface";
            if (hits == _hits.Length)
                return -1f;
            var witnessedExit = false;
            for (var i = 0; i < hits; i++)
            {
                var hit = _hits[i];
                if (Classify(hit.collider, player, target) != Blocker.Solid)
                    continue;
                var departure = Array.IndexOf(_departures, hit.collider, 0, departures);
                if (hit.distance <= 0.0001f || departure < 0 ||
                    exit - hit.distance > _departureDistances[departure] + 2f * ContactSkin ||
                    Vector3.Dot(hit.normal, direction) <= 0.001f)
                {
                    obstruction = hit.collider;
                    contact = hit;
                    return -1f;
                }
                witnessedExit = true;
            }
            failure = "near-plane departure has no confirmed surface";
            return witnessedExit ? exit : -1f;
        }

        private bool TryDeparture(Collider collider, Vector3 center, Vector3 extent, Quaternion rotation,
            Vector3 direction, out float distance)
        {
            distance = 0f;
            var probe = PenetrationBox(extent);
            if (!Physics.ComputePenetration(probe, center, rotation, collider, collider.transform.position,
                    collider.transform.rotation, out var normal, out var depth))
            {
                // Concave physics shapes can give no penetration vector at a
                // triangle boundary. Use the actual nearby surface as a witness,
                // never the mesh's outer bounds.
                if (!collider.Raycast(new Ray(center + direction * PlaneDepartureLimit, -direction),
                        out var hit, PlaneDepartureLimit + ContactSkin))
                    return false;
                normal = hit.normal;
                var offset = Vector3.Dot(center - hit.point, normal);
                var local = Quaternion.Inverse(rotation) * normal;
                var support = Mathf.Abs(local.x) * extent.x + Mathf.Abs(local.y) * extent.y + Mathf.Abs(local.z) * extent.z;
                if (offset < -ContactSkin || offset > support + ContactSkin)
                    return false;
                depth = Mathf.Max(0f, support - offset);
            }
            var outward = Vector3.Dot(normal, direction);
            if (outward <= 0.001f)
                return false;
            distance = (depth + ContactSkin) / outward;
            return true;
        }

        private BoxCollider PenetrationBox(Vector3 extent)
        {
            // ComputePenetration takes an explicit pose and does not require a
            // registered collider in the physics scene.
            if (_penetrationBox == null)
            {
                var query = new GameObject("Luma Lens clearance query") { hideFlags = HideFlags.HideAndDontSave };
                query.SetActive(false);
                _penetrationBox = query.AddComponent<BoxCollider>();
            }
            _penetrationBox.size = extent * 2f;
            return _penetrationBox;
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
        internal readonly Collider? EyeOverlap;
        internal readonly Collider? PlaneOverlap;
        internal readonly float RecoveryFloor;
        internal readonly float DepartureLength;

        internal ClearanceReport(string reason, Collider? collider, Vector3 point, Vector3 normal, float hitDistance,
            CameraClearance.Blocker ignored, Collider? ignoredCollider, int mask, float desired, float safe,
            float effective, Vector3 center, Vector3 probeStart, float probeLength, Vector3 extent,
            Quaternion rotation, float near, bool recovering, Collider? eyeOverlap, Collider? planeOverlap, float recoveryFloor,
            float departureLength)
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
            EyeOverlap = eyeOverlap;
            PlaneOverlap = planeOverlap;
            RecoveryFloor = recoveryFloor;
            DepartureLength = departureLength;
        }
    }
#endif
}
