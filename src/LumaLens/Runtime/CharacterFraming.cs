using LumaLens.Core;
using UnityEngine;

namespace LumaLens.Runtime
{
    internal static class CharacterFraming
    {
        internal static float? MeasureTorsoRise(Component player, Transform pivot)
        {
            // Physics is optional for this estimate. Use the configured cap when no suitable body is exposed.
            var capsuleType = GameTypes.Exact("UnityEngine.PhysicsModule", "UnityEngine.CapsuleCollider");
            var controllerType = GameTypes.Exact("UnityEngine.PhysicsModule", "UnityEngine.CharacterController");
            var colliderType = GameTypes.Exact("UnityEngine.PhysicsModule", "UnityEngine.Collider");
            var boundsGetter = MemberAccess.Getter(colliderType, "bounds", typeof(Bounds));
            if (boundsGetter == null)
                return null;

            Component? body = null;
            if (controllerType != null)
                body = player.GetComponentInChildren(controllerType);
            if (body == null && capsuleType != null)
            {
                var capsule = player.GetComponent(capsuleType) ?? pivot.GetComponent(capsuleType);
                var trigger = MemberAccess.Getter(colliderType, "isTrigger", typeof(bool));
                var axis = MemberAccess.Getter(capsuleType, "direction", typeof(int));
                if (capsule != null && trigger?.Invoke(capsule, null) is false && axis?.Invoke(capsule, null) is 1)
                    body = capsule;
            }

            if (body == null || !(boundsGetter.Invoke(body, null) is Bounds bounds))
                return null;

            return FramingSettings.TorsoRise(bounds.min.y, bounds.size.y, pivot.position.y);
        }
    }
}
