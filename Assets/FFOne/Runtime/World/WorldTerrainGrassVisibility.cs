using UnityEngine;

namespace FFOne.Runtime.World
{
    // Match Bevy's AABB-centered VisibilityRange, including the chunk radius.
    public sealed class WorldTerrainGrassVisibility : MonoBehaviour
    {
        public float Distance = 80;
        MeshRenderer target;
        Camera view;
        bool vegetation = true;

        internal void Configure(Camera camera, bool visible)
        {
            view = camera;
            vegetation = visible;
            if (target && !visible) target.enabled = false;
        }
        void Awake() => target = GetComponent<MeshRenderer>();
        void LateUpdate()
        {
            if (!vegetation) return;
            var camera = view ? view : Camera.main;
            if (!camera || !target) return;
            Bounds bounds = target.bounds;
            float end = Distance + bounds.extents.magnitude;
            target.enabled = (camera.transform.position - bounds.center).sqrMagnitude <= end * end;
        }
    }
}
