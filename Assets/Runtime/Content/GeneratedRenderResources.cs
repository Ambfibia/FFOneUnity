using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Content
{
    // Only for objects created with a runtime model or preview, never its source assets.
    // Edit Mode also destroys generated hierarchies without running gameplay scripts.
    [ExecuteAlways, DisallowMultipleComponent]
    internal sealed class GeneratedRenderResources : MonoBehaviour
    {
        readonly List<Object> owned = new();
        internal event System.Action Disabled;
        internal event System.Action Destroyed;

        internal static GeneratedRenderResources For(GameObject owner)
        {
            if (owner.activeInHierarchy)
            {
                if (owner.TryGetComponent<GeneratedRenderResources>(out var existing)) return existing;
                return owner.AddComponent<GeneratedRenderResources>();
            }

            // Unity can skip OnDestroy for a model discarded before its first activation.
            // Activate the resource owner before parenting it, without waking the model.
            var child = new GameObject("Generated render resources");
            var resources = child.AddComponent<GeneratedRenderResources>();
            child.transform.SetParent(owner.transform, false);
            return resources;
        }

        internal T Own<T>(T resource) where T : Object
        {
            owned.Add(resource);
            return resource;
        }

        internal void Release(Object resource)
        {
            if (owned.Remove(resource)) CoreUtils.Destroy(resource);
        }

        void OnDisable() => Disabled?.Invoke();

        void OnDestroy()
        {
            // Detach consumers while their generated objects are still valid.
            try { Destroyed?.Invoke(); }
            finally
            {
                Destroyed = null;
                Disabled = null;
                foreach (var resource in owned) CoreUtils.Destroy(resource);
                owned.Clear();
            }
        }
    }
}
