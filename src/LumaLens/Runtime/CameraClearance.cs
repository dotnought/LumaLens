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
        private const int MaximumQueryResults = 256;
        private RaycastHit[] _hits = new RaycastHit[32];
        private Collider[] _overlaps = new Collider[32];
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
        private float _predictiveDistance = float.NaN;
        private Vector3 _previousPivot;
        private Vector3 _previousOffset;
        private bool _hasMotionSample;
        private int _cacheIndex;

        internal int Mask => _terrain >= 0 ? (1 << _terrain) | 1 : 0;

        internal void Reset()
        {
            _distance = _predictiveDistance = float.NaN;
            _hasMotionSample = false;
        }

        internal void ForgetLevel()
        {
            Reset();
            Array.Clear(_classified, 0, _classified.Length);
            Array.Clear(_transitionClassified, 0, _transitionClassified.Length);
        }

        internal float Resolve(Camera camera, Vector3 pivot, Vector3 backward, float desired, Transform? player,
            Transform? target, float dt, float recovery, bool predictive, float inward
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
            var localCenter = (min + max) * 0.5f;
            var near = localCenter.z;
            var extent = (max - min) * 0.5f;
            extent.z += PlaneHalfDepth;
            var query = new OrbitQuery(this, pivot, backward, rotation * localCenter, extent, rotation, player, target);
            var minimum = Mathf.Min(near, desired);
            var visibility = query.Visibility(desired);
            var result = OrbitClearance.Solve(ref query, minimum, desired, visibility);
            var safe = result.Distance;

            // Settling outward must start on the clear side of the interval. An
            // old distance can otherwise leave the eye or near plane inside it.
            var baseline = CameraMath.RecoverDistance(desired, safe, _distance, dt, recovery);
            if (!float.IsNaN(result.ClearStart))
                baseline = Mathf.Max(result.ClearStart, baseline);
            _distance = baseline < desired ? baseline : float.NaN;

            var soft = desired;
            var effective = baseline;
            if (predictive)
            {
                soft = Predict(pivot, backward * desired, desired, rotation, localCenter, extent, player, target,
                    dt, CameraMath.Finite(result.ClearStart));
                effective = CameraMath.PredictiveDistance(safe, result.ClearStart, soft,
                    CameraMath.Finite(_predictiveDistance) ? _predictiveDistance : baseline, dt, inward, recovery);
                _predictiveDistance = effective;
            }
            else
            {
                _hasMotionSample = false;
                _predictiveDistance = float.NaN;
            }
#if LUMALENS_DEV
            var rayBound = result.Limit == OrbitLimit.Visibility ||
                (visibility < desired && float.IsNaN(result.ClearStart));
            var hit = rayBound ? query.VisibilityHit : query.SweepHit;
            var collider = result.Limit == OrbitLimit.EndOverlap || result.Limit == OrbitLimit.NoClearPose
                ? query.PoseBlocker : hit.collider;
            var probeStart = float.IsNaN(result.ClearStart) ? minimum : result.ClearStart;
            report = new ClearanceReport(result.Limit, collider,
                hit.point, hit.normal, rayBound ? query.VisibilityContact : query.SweepContact,
                query.Ignored, query.IgnoredCollider, Mask, desired, safe, effective,
                pivot + query.NearOffset + backward * minimum, pivot + query.NearOffset + backward * probeStart,
                float.IsNaN(result.ClearStart) ? 0f : Mathf.Max(0f, visibility - probeStart),
                extent, rotation, near, effective < Mathf.Min(safe, soft), query.InitialEye, query.InitialPlane, result.ClearStart,
                visibility, query.VisibilityUnknown, query.PoseChecks, query.PoseBlocker, soft, baseline);
#endif
            return effective;
        }

        private float Predict(Vector3 pivot, Vector3 offset, float desired, Quaternion rotation, Vector3 near,
            Vector3 extent, Transform? player, Transform? target, float dt, bool currentPathKnown)
        {
            var pivotStep = pivot - _previousPivot;
            var offsetStep = offset - _previousOffset;
            var hasMotion = _hasMotionSample;
            (_previousPivot, _previousOffset, _hasMotionSample) = (pivot, offset, true);
            if (!hasMotion || !currentPathKnown || dt <= 0f || dt > 0.12f ||
                pivotStep.sqrMagnitude > 4f || offsetStep.sqrMagnitude > 9f)
                return desired;

            // Lyra's secondary feelers inform the soft limit only. Use two
            // time slices of the requested orbit around its current pose, so
            // stationary cameras do not contract merely for having a wall nearby.
            var lookAhead = 0.22f / Mathf.Max(0.004f, dt);
            var pivotLead = Vector3.ClampMagnitude(pivotStep * lookAhead, 1.25f);
            var orbitLead = Vector3.ClampMagnitude(offsetStep * lookAhead, Mathf.Min(2.5f, desired * 0.33f));
            if (pivotLead.sqrMagnitude + orbitLead.sqrMagnitude < 0.0016f)
                return desired;

            var nearFeeler = Feeler(0.5f, 1f);
            var farFeeler = Feeler(1f, 0.75f);
            return Mathf.Min(nearFeeler, farFeeler);

            float Feeler(float fraction, float weight)
            {
                var futureOffset = offset + orbitLead * fraction;
                var futureDistance = futureOffset.magnitude;
                var futureDirection = futureOffset / futureDistance;
                var futureRotation = Quaternion.FromToRotation(offset, futureOffset) * rotation;
                var future = new OrbitQuery(this, pivot + pivotLead * fraction, futureDirection, futureRotation * near,
                    extent, futureRotation, player, target);
                var visibility = future.Visibility(futureDistance);
                var result = OrbitClearance.Solve(ref future, Mathf.Min(near.z, futureDistance), futureDistance, visibility);
                return CameraMath.FeelerDistance(desired, futureDistance, result, weight);
            }
        }

        private struct OrbitQuery : IOrbitCollision
        {
            private readonly CameraClearance _owner;
            private readonly Vector3 _pivot;
            private readonly Vector3 _backward;
            internal readonly Vector3 NearOffset;
            private readonly Vector3 _extent;
            private readonly Quaternion _rotation;
            private readonly Transform? _player;
            private readonly Transform? _target;

#if LUMALENS_DEV
            internal RaycastHit VisibilityHit;
            internal RaycastHit SweepHit;
            internal float VisibilityContact;
            internal float SweepContact;
            internal CameraClearance.Blocker Ignored;
            internal Collider? IgnoredCollider;
            internal Collider? InitialEye;
            internal Collider? InitialPlane;
            internal Collider? PoseBlocker;
            internal int PoseChecks;
            internal bool VisibilityUnknown;
#endif

            internal OrbitQuery(CameraClearance owner, Vector3 pivot, Vector3 backward, Vector3 nearOffset,
                Vector3 extent, Quaternion rotation, Transform? player, Transform? target) : this()
            {
                _owner = owner;
                _pivot = pivot;
                _backward = backward;
                NearOffset = nearOffset;
                _extent = extent;
                _rotation = rotation;
                _player = player;
                _target = target;
#if LUMALENS_DEV
                VisibilityContact = SweepContact = float.NaN;
#endif
            }

            internal float Visibility(float desired)
            {
                // Visibility is a point ray from the focus. Its first real hit
                // bounds the search even if a clear camera pose exists beyond it.
                var reach = Cast(_pivot, 0f, desired, QueryKind.Visibility, out var hit);
#if LUMALENS_DEV
                VisibilityUnknown = float.IsNaN(reach);
                VisibilityHit = hit;
                if (hit.collider != null)
                    VisibilityContact = hit.distance;
#endif
                return float.IsNaN(reach) ? desired : reach;
            }

            public OrbitPose Pose(float distance)
            {
                var eye = _pivot + _backward * distance;
                var eyes = Overlap(eye, false, out var eyeBlocker);
                var plane = Overlap(eye + NearOffset, true, out var planeBlocker);
#if LUMALENS_DEV
                if (PoseChecks++ == 0)
                    (InitialEye, InitialPlane) = (eyeBlocker, planeBlocker);
                if (planeBlocker != null || eyeBlocker != null)
                    PoseBlocker = planeBlocker ?? eyeBlocker;
#endif
                if (eyes == OrbitPose.Occupied || plane == OrbitPose.Occupied)
                    return OrbitPose.Occupied;
                return eyes == OrbitPose.Unknown || plane == OrbitPose.Unknown ? OrbitPose.Unknown : OrbitPose.Clear;
            }

            public float Sweep(float start, float end)
            {
                var eye = _pivot + _backward * start;
                var near = Cast(eye + NearOffset, start, end, QueryKind.NearPlane, out var nearHit);
                var body = Cast(eye, start, end, QueryKind.Eye, out var eyeHit);
#if LUMALENS_DEV
                SweepHit = near <= body ? nearHit : eyeHit;
                if (SweepHit.collider != null)
                    SweepContact = start + SweepHit.distance;
#endif
                return float.IsNaN(near) || float.IsNaN(body) ? float.NaN : Mathf.Min(near, body);
            }

            private OrbitPose Overlap(Vector3 center, bool plane, out Collider? blocker)
            {
                blocker = null;
                while (true)
                {
                    var hits = _owner._overlaps;
                    var count = plane
                        ? Physics.OverlapBoxNonAlloc(center, _extent, hits, _rotation, _owner.Mask, QueryTriggerInteraction.Ignore)
                        : Physics.OverlapSphereNonAlloc(center, ContactSkin, hits, _owner.Mask, QueryTriggerInteraction.Ignore);
                    for (var i = 0; i < count; i++)
                    {
                        if (Solid(hits[i]))
                        {
                            blocker = hits[i];
                            return OrbitPose.Occupied;
                        }
                    }
                    if (count < hits.Length)
                        return OrbitPose.Clear;
                    if (hits.Length == MaximumQueryResults)
                        return OrbitPose.Unknown;
                    Array.Resize(ref _owner._overlaps, hits.Length * 2);
                }
            }

            private float Cast(Vector3 center, float start, float end, QueryKind kind, out RaycastHit contact)
            {
                contact = default;
                var length = end - start;
                if (length <= 0f)
                    return end;
                RaycastHit[] hits;
                int count;
                while (true)
                {
                    hits = _owner._hits;
                    count = kind switch
                    {
                        QueryKind.NearPlane => Physics.BoxCastNonAlloc(center, _extent, _backward, hits,
                            _rotation, length, _owner.Mask, QueryTriggerInteraction.Ignore),
                        QueryKind.Eye => Physics.SphereCastNonAlloc(center, ContactSkin, _backward, hits,
                            length, _owner.Mask, QueryTriggerInteraction.Ignore),
                        _ => Physics.RaycastNonAlloc(center, _backward, hits, length, _owner.Mask, QueryTriggerInteraction.Ignore)
                    };
                    if (count < hits.Length)
                        break;
                    if (hits.Length == MaximumQueryResults)
                        return float.NaN;
                    Array.Resize(ref _owner._hits, hits.Length * 2);
                }
                var nearest = length;
                for (var i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!Solid(hit.collider) || hit.distance >= nearest)
                        continue;
                    // A surface touching the focus and facing away from the ray
                    // cannot occlude it. Other ray hits limit even a clear end pose.
                    if (kind == QueryKind.Visibility && hit.distance <= ContactSkin &&
                        Vector3.Dot(hit.normal, _backward) > 0f)
                        continue;
                    nearest = hit.distance;
                    contact = hit;
                }
                if (nearest == length)
                    return end;
                var floor = kind == QueryKind.Visibility ? Mathf.Min(MinimumDistance, end) : start;
                return Mathf.Max(floor, start + nearest - ContactSkin);
            }

            private bool Solid(Collider? collider)
            {
                var kind = _owner.Classify(collider, _player, _target);
#if LUMALENS_DEV
                if (kind != CameraClearance.Blocker.None && kind != CameraClearance.Blocker.Solid)
                    (Ignored, IgnoredCollider) = (kind, collider);
#endif
                return kind == CameraClearance.Blocker.Solid;
            }

            private enum QueryKind { Visibility, Eye, NearPlane }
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
        internal readonly bool Ambiguous;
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
        internal readonly float ClearStart;
        internal readonly float VisibilityLimit;
        internal readonly bool VisibilityUnknown;
        internal readonly int PoseChecks;
        internal readonly Collider? PoseBlocker;
        internal readonly float Soft;
        internal readonly float Baseline;

        internal ClearanceReport(OrbitLimit limit, Collider? collider, Vector3 point, Vector3 normal, float hitDistance,
            CameraClearance.Blocker ignored, Collider? ignoredCollider, int mask, float desired, float safe,
            float effective, Vector3 center, Vector3 probeStart, float probeLength, Vector3 extent,
            Quaternion rotation, float near, bool recovering, Collider? eyeOverlap, Collider? planeOverlap, float clearStart,
            float visibilityLimit, bool visibilityUnknown, int poseChecks, Collider? poseBlocker, float soft, float baseline)
        {
            Blocked = safe < desired;
            Reason = limit.ToString();
            Ambiguous = visibilityUnknown || limit == OrbitLimit.NoClearPose ||
                limit == OrbitLimit.PoseQuerySaturated || limit == OrbitLimit.SweepQuerySaturated;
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
            ClearStart = clearStart;
            VisibilityLimit = visibilityLimit;
            VisibilityUnknown = visibilityUnknown;
            PoseChecks = poseChecks;
            PoseBlocker = poseBlocker;
            Soft = soft;
            Baseline = baseline;
        }
    }
#endif
}
