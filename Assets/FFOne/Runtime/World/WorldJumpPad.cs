using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldJumpPad
    {
        readonly WorldBehaviour owner;
        readonly List<Transform> models;
        readonly Vector3 center;
        readonly float radius;
        internal readonly float Power;

        // Strong pads are still ascending when the automatic impulse period expires.
        internal static bool KeepImpulse(float age, bool jumpHeld) => age < 2.5f || jumpHeld;

        internal WorldJumpPad(WorldBehaviour owner, JToken trigger, JToken volume)
        {
            this.owner = owner;
            models = owner.Resolve(trigger);
            var placement = owner.transform.localToWorldMatrix * WorldBehaviour.NativeMatrix(volume["worldMatrix"]);
            center = placement.MultiplyPoint3x4(WorldBehaviour.Vector(volume["center"]));
            var scale = placement.lossyScale;
            radius = ((float?)volume["radius"] ?? 0) *
                Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            Power = (float?)trigger["addPower"] ?? 0;
        }

        internal bool Valid => models.Count > 0 && float.IsFinite(Power) && Power > 0 && float.IsFinite(radius) && radius > 0;

        internal bool Supports(Collider surface)
        {
            if (!surface || !owner || !owner.isActiveAndEnabled || !owner.Ready) return false;
            foreach (var model in models)
                if (model && surface.transform.IsChildOf(model)) return true;
            return false;
        }

        internal float DistanceSquared(Vector3 midpoint, float halfSegment, float motorRadius)
        {
            var offset = center - midpoint;
            offset.y -= Mathf.Clamp(offset.y, -halfSegment, halfSegment);
            float reach = radius + motorRadius;
            return offset.sqrMagnitude <= reach * reach ? offset.sqrMagnitude : float.PositiveInfinity;
        }
    }

    // Entering the sphere only arms the pad. The motor must also touch that pad's own surface.
    internal struct JumpPadContact
    {
        WorldJumpPad inside, armed;
        float expires;

        internal void Update(WorldJumpPad current, float now)
        {
            if (current != inside && current != null)
            {
                armed = current;
                expires = now + 3;
            }
            inside = current;
            if (now > expires) armed = null;
        }

        internal float Consume(Collider surface)
        {
            if (armed == null || !armed.Supports(surface)) return 0;
            float power = armed.Power;
            armed = null;
            return power;
        }
    }
}
