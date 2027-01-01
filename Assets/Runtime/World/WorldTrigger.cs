using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public class WorldTrigger : MonoBehaviour
    {
        [SerializeField] Collider volume;

        public Collider Volume
        {
            get => volume;
            internal set => volume = value;
        }

        internal bool Active => isActiveAndEnabled && volume && volume.enabled && volume.isTrigger;
        internal virtual Vector3 SelectionPoint => volume.bounds.center;
        internal event Action<Collider> Disabled;

        protected void Reset()
        {
            // Keep any solid support on the same object intact when adding the behaviour.
            foreach (var collider in GetComponents<Collider>())
            {
                if (!collider.isTrigger) continue;
                volume = collider;
                return;
            }
            volume = gameObject.AddComponent<SphereCollider>();
            volume.isTrigger = true;
        }

        // PhysX does not send an exit when a cell or its collider disappears.
        protected virtual void OnDisable() => Disabled?.Invoke(volume);

        protected void SetVolumeEnabled(bool value)
        {
            volume.enabled = value;
            if (!value) Disabled?.Invoke(volume);
        }
    }
}
