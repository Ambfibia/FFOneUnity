using System.Collections.Generic;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent, RequireComponent(typeof(CharacterController))]
    internal sealed class PlayerWorldContacts : MonoBehaviour
    {
        readonly Dictionary<Collider, WorldTrigger> contacts = new();

        void OnTriggerEnter(Collider other) => Register(other);

        void OnTriggerStay(Collider other)
        {
            // A behaviour can be re-enabled without its colliders separating.
            if (!contacts.ContainsKey(other)) Register(other);
        }

        void OnTriggerExit(Collider other) => Remove(other);

        void Register(Collider other)
        {
            if (!isActiveAndEnabled || !other.TryGetComponent<WorldTrigger>(out var trigger) ||
                trigger.Volume != other || !trigger.Active || !contacts.TryAdd(other, trigger)) return;
            trigger.Disabled += Remove;
        }

        void Remove(Collider other)
        {
            if (contacts.Remove(other, out var trigger)) trigger.Disabled -= Remove;
        }

        void OnDisable() => Clear();

        internal void Clear()
        {
            foreach (var trigger in contacts.Values) trigger.Disabled -= Remove;
            contacts.Clear();
        }

        internal bool Touching(WorldTrigger trigger) =>
            contacts.Count != 0 && trigger && trigger.Active && contacts.ContainsKey(trigger.Volume);

        internal T Nearest<T>(WorldStreamer stream) where T : WorldTrigger
        {
            T nearest = null;
            float best = float.PositiveInfinity;
            foreach (var contact in contacts.Values)
            {
                if (contact is not T candidate || !candidate.Active || !stream.Owns(candidate.Volume)) continue;
                float distance = (candidate.SelectionPoint - transform.position).sqrMagnitude;
                if (distance >= best) continue;
                nearest = candidate;
                best = distance;
            }
            return nearest;
        }
    }
}
