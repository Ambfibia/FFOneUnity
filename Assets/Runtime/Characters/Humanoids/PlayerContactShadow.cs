using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Characters
{
    public sealed class PlayerContactShadow : MonoBehaviour
    {
        const float MaxDrop = 8f;
        // All contact shadows use the same plane and material. Creating them per actor
        // can block on the asset loader while a neighbouring cell is streaming.
        static Mesh sharedMesh;
        static Material sharedMaterial;
        static int users;
        readonly RaycastHit[] hits = new RaycastHit[16];
        MeshRenderer mark;
        bool usesSharedResources;
        internal World.NetworkWorldEntities Replicas { private get; set; }

        void OnEnable()
        {
            if (mark) mark.gameObject.SetActive(true);
        }

        void OnDisable()
        {
            // Actor visibility updates can re-enable every renderer in the hierarchy.
            if (mark) mark.gameObject.SetActive(false);
        }

        void Start()
        {
            if (users == 0)
            {
                var shader = Resources.Load<Shader>("PlayerContactShadow");
                if (!shader) { enabled = false; return; }
                sharedMaterial = new Material(shader);
                sharedMesh = new Mesh { name = "Contact shadow plane" };
                sharedMesh.vertices = new[] { new Vector3(-1, 0, -1), new Vector3(-1, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 0, -1) };
                sharedMesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
                sharedMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            }
            users++;
            usesSharedResources = true;
        }

        void CreateSurface()
        {
            var surface = new GameObject("Player contact shadow");
            surface.transform.SetParent(transform, false);
            surface.layer = gameObject.layer;
            surface.AddComponent<MeshFilter>().sharedMesh = sharedMesh;
            mark = surface.AddComponent<MeshRenderer>();
            mark.sharedMaterial = sharedMaterial;
            mark.shadowCastingMode = ShadowCastingMode.Off;
            mark.receiveShadows = false;
            mark.enabled = false;
        }

        void LateUpdate()
        {
            // Creating a renderer can take Unity's asset loader lock. Existing shadows
            // still follow the ground while new ones wait for incoming scenes and rigs.
            if (!mark)
            {
                if (!usesSharedResources || Replicas && Replicas.WaitingForAssets) return;
                CreateSurface();
            }
            Vector3 origin = transform.position + Vector3.up * .35f;
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, hits, MaxDrop + .35f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float nearest = float.PositiveInfinity;
            RaycastHit ground = default;
            for (int i = 0; i < count; i++)
            {
                var hit = hits[i];
                if (hit.distance >= nearest || hit.normal.y < .5f || hit.collider.transform.IsChildOf(transform)) continue;
                nearest = hit.distance;
                ground = hit;
            }
            mark.enabled = float.IsFinite(nearest);
            if (!mark.enabled) return;
            mark.transform.SetPositionAndRotation(ground.point + ground.normal * .025f, Quaternion.FromToRotation(Vector3.up, ground.normal));
            mark.transform.localScale = Vector3.one * (.58f * (1 + .04f * Mathf.Max(0, nearest - .35f)));
        }

        void OnDestroy()
        {
            if (mark) Destroy(mark.gameObject);
            if (!usesSharedResources || --users != 0) return;
            Destroy(sharedMesh);
            Destroy(sharedMaterial);
            sharedMesh = null;
            sharedMaterial = null;
        }
    }
}
