using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldZipline
    {
        internal readonly WorldSceneZipline Owner;
        internal Vector3 Start => Owner.StartPoint;
        internal Vector3 End => Owner.transform.TransformPoint(Owner.To);
        internal float Speed => Mathf.Abs(Owner.Speed);
        internal bool Active => Owner && Owner.Active && Owner.Route == this;

        internal WorldZipline(WorldSceneZipline route) => Owner = route;

        internal bool Valid
        {
            get
            {
                float length = Vector3.Distance(Start, End);
                return float.IsFinite(length) && length > .01f && float.IsFinite(Speed) && Speed > 0;
            }
        }
    }
}
