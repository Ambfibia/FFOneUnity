using FFOne.Content;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    // Editor previews also clone materials. Only this passive owner needs the destroy callback.
    [ExecuteAlways, DisallowMultipleComponent]
    internal sealed class WorldRendererMaterials : MonoBehaviour
    {
        Renderer target;
        GeneratedRenderResources inactiveOwner;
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
                // A never-activated preview may skip this component's OnDestroy.
                if (!renderer.gameObject.activeInHierarchy)
                    owner.inactiveOwner = GeneratedRenderResources.For(renderer.gameObject);
                for (int i = 0; i < owner.instances.Length; i++)
                {
                    if (!owner.originals[i]) continue;
                    owner.instances[i] = new Material(owner.originals[i]);
                    if (owner.inactiveOwner) owner.inactiveOwner.Own(owner.instances[i]);
                }
                renderer.sharedMaterials = owner.instances;
            }
            return owner.instances;
        }

        void OnDestroy()
        {
            if (instances == null) return;
            if (target) target.sharedMaterials = originals;
            foreach (var material in instances)
            {
                if (inactiveOwner) inactiveOwner.Release(material);
                else CoreUtils.Destroy(material);
            }
            instances = null;
        }
    }
}
