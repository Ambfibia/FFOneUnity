using System;
using System.IO;
using UnityEngine;

namespace FFOne.World
{
    internal static class WorldEffectElements
    {
        internal static void Spawn(WorldSceneEffect.Element element, Transform root,
            WorldEffectParticles particles, uint seed, Camera view)
        {
            var definition = element.Definition;
            if (!definition) throw new InvalidDataException("Missing effect prefab");
            string name = "EP effect " + definition.Id;

            // Particle-only elements (ES594) use the same emission budget as the cell.
            if (!definition.Model && definition.ElementParticles.Length != 0)
            {
                var pivot = new GameObject(name).transform;
                pivot.SetParent(root, false);
                Place(pivot, element);
                particles.BindElement(definition, pivot, seed, view);
                return;
            }

            if (!definition.Model) throw new InvalidDataException("Missing model for " + name);
            var playback = UnityEngine.Object.Instantiate(definition, root, false);
            playback.name = name;
            Place(playback.transform, element);
            foreach (var target in playback.GetComponentsInChildren<Transform>(true))
            {
                if (target.name.Contains("BillboardCamera", StringComparison.Ordinal)) WorldBillboard.Attach(target, 0, view);
                else if (target.name.Contains("BillboardUp", StringComparison.Ordinal)) WorldBillboard.Attach(target, 1, view);
            }
        }

        static void Place(Transform target, WorldSceneEffect.Element element)
        {
            target.SetLocalPositionAndRotation(element.Position, element.Rotation.normalized);
            target.localScale = Vector3.one * element.Scale;
        }
    }
}
