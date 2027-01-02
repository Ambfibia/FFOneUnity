using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    // Some posts and their lanterns are separate prefab instances in a cell.
    // Both follow the same world clock even when the light is culled at distance.
    [DisallowMultipleComponent, RequireComponent(typeof(MeshRenderer))]
    public sealed class WorldLampPost : MonoBehaviour
    {
        [SerializeField] MeshRenderer post;
        WorldCameraProjection projection;
        ShadowCastingMode authored;

        void Awake()
        {
            if (!post) post = GetComponent<MeshRenderer>();
            authored = post.shadowCastingMode;
        }

        void OnEnable()
        {
            var camera = WorldStreamer.ViewFor(gameObject.scene);
            if (!camera || !camera.TryGetComponent(out projection)) return;
            projection.StreetLampsChanged += SetLit;
            SetLit(projection.StreetLampsOn);
        }

        void SetLit(bool lit) => post.shadowCastingMode = lit ? ShadowCastingMode.Off : authored;

        void OnDisable()
        {
            if (projection) projection.StreetLampsChanged -= SetLit;
            if (post) SetLit(false);
            projection = null;
        }
    }
}
