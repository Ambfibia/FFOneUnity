using System;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Tutorial;
using UnityEngine;

namespace FFOne.Content
{
    [Serializable] public struct NativeEffectKey
    {
        public float Time;
        public Vector3 Translation;
        public bool Emit;
    }
    [Serializable]
    public struct EffectEmitterBinding
    {
        public string Id;
        public ParticleSystem System;
        public MeshRenderer Billboard;
        public NativeEffectKey[] Keys;
        public Material TutorialMaterial;

        public Material WorldMaterial => System ? System.GetComponent<ParticleSystemRenderer>().sharedMaterial : null;
    }
    [Serializable] public sealed class NativeEffectFloatCurve
    {
        public string Path, Attribute;
        public AnimationCurve Curve;
    }
    [Serializable] public sealed class NativeEffectMeshMaterial
    {
        public string SourceName;
        public Material Material;
    }
    internal static class EffectPrefabs
    {
        // Some projectile prefabs also serve as a pickup or an impact (bullet 172).
        public static string Resource(int id, bool projectile = false) =>
            "vfx/" + (projectile || id is 15 or 391 or 848 ? "projectiles" : "effects") + "/es" + id;
        public static string VehicleResource(string style) => "vfx/vehicles/" + style;

        // Addressables publishes the root GameObject. A component is not a separate asset.
        public static TutorialEffectPlayback Load(string address) =>
            Playback(ContentAssets.Gameplay.Load<GameObject>(address));

        public static async Task<TutorialEffectPlayback> GetAsync(string address, CancellationToken cancellation = default,
            ContentAssets.Scope scope = null) =>
            Playback(await (scope ?? ContentAssets.Gameplay).GetAsync<GameObject>(address, cancellation));

        static TutorialEffectPlayback Playback(GameObject prefab) =>
            prefab ? prefab.GetComponent<TutorialEffectPlayback>() : null;
    }
}
