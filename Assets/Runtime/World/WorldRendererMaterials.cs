using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    // Animation and race glow can modify the same renderer. Its instances live with it.
    [DisallowMultipleComponent]
    internal sealed class WorldRendererMaterials : MonoBehaviour
    {
        Renderer target;
        Material[] originals, instances;

        internal static Material[] For(Renderer renderer)
        {
            if (!renderer.TryGetComponent<WorldRendererMaterials>(out var owner))
                owner = renderer.gameObject.AddComponent<WorldRendererMaterials>();
            if (owner.instances == null)
            {
                // Clone the final cell materials so later batches cannot replace animated slots.
                WorldObjectRange.PrepareModel(renderer.transform);
                owner.target = renderer;
                owner.originals = renderer.sharedMaterials;
                owner.instances = new Material[owner.originals.Length];
                for (int i = 0; i < owner.instances.Length; i++)
                    if (owner.originals[i]) owner.instances[i] = new Material(owner.originals[i]);
                renderer.sharedMaterials = owner.instances;
            }
            return owner.instances;
        }

        void OnDestroy()
        {
            if (instances == null) return;
            if (target) target.sharedMaterials = originals;
            foreach (var material in instances) CoreUtils.Destroy(material);
            instances = null;
        }
    }
}
