using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using UnityEngine;
using Object=UnityEngine.Object;

namespace FFOne.Tutorial
{
    // A cheap playback view of published assets. No closure parsing, texture decode
    // or immutable material allocation occurs when an effect instance is spawned.
    internal sealed class TutorialEffectAssets : IDisposable
    {
        internal TutorialEffectPlayback Definition;
        internal bool WorldShader;
        internal int Id => Definition.Id;
        internal GameObject Model;
        internal EffectEmitterBinding[] Emitters => Definition.Emitters;
        internal NativeEffectFloatCurve[] FloatCurves => Definition.FloatCurves;
        internal Renderer WeaponTrail => WorldShader ? Definition.WeaponTrail : null;
        internal Material TrailMaterial => WorldShader?Definition.WorldTrailMaterial:Definition.TutorialTrailMaterial;
        internal int TrailLength => Definition.TrailLength;
        internal float TrailHeight => Definition.TrailHeight;
        internal float TrailStep => Definition.TrailStep;
        internal float MaximumTimer => Definition.MaximumTimer;
        internal float LongestLifetime => Definition.LongestLifetime;
        internal bool DisableUpdate => Definition.DisableUpdate;
        internal static async Task PreloadAsync(int id,CancellationToken cancellation)
        {
            var definition = await EffectPrefabs.GetAsync(EffectPrefabs.Resource(id), cancellation);
            if (!definition) throw new InvalidDataException("Missing VFX prefab ES" + id);
        }
        internal static TutorialEffectAssets Load(int id,string modelPath,bool projectile=false,bool worldShader=false,bool defaultModel=false)
        {
            var definition = EffectPrefabs.Load(EffectPrefabs.Resource(id, projectile));
            if (!definition) throw new InvalidDataException("Missing VFX prefab ES" + id);
            return FromDefinition(definition,modelPath,worldShader,defaultModel);
        }
        internal TutorialEffectPlayback Instantiate(Transform parent) => Object.Instantiate(Definition, parent, false);

        internal static TutorialEffectAssets FromDefinition(TutorialEffectPlayback definition,string modelPath=null,bool worldShader=false,bool defaultModel=false)
        {
            if (!definition) throw new InvalidDataException("Missing VFX prefab");
            var model = defaultModel || modelPath != null ? definition.Model : null;
            if (modelPath != null && (!model || modelPath != definition.ModelPath))
                throw new InvalidDataException("Missing nested effect model " + modelPath);
            var result=new TutorialEffectAssets{Definition=definition,WorldShader=worldShader,Model=model};
            if (result.WeaponTrail)
            {
                if (result.WeaponTrail is not (LineRenderer or TrailRenderer) || !result.WeaponTrail.sharedMaterial)
                    throw new InvalidDataException("Unsupported weapon trail prefab ES" + definition.Id);
            }
            else if (definition.TrailLength > 0 && !result.TrailMaterial)
                throw new InvalidDataException("Unsupported published trail material ES" + definition.Id);
            if (definition.Emitters.Any(p => !p.System || p.Keys == null || p.Keys.Length == 0 ||
                !(worldShader ? p.WorldMaterial : p.TutorialMaterial)))
                throw new InvalidDataException("Incomplete particle binding ES" + definition.Id);
            return result;
        }
        internal Material ParticleMaterial(EffectEmitterBinding emitter) => WorldShader ? emitter.WorldMaterial : emitter.TutorialMaterial;

        // A loaded definition can still contain lazy material and texture references.
        // Resolve them under the loading screen, before the first particle cull or animation event.
        internal void PrepareRendering()
        {
            foreach (var emitter in Emitters)
                PrepareTexture(emitter.Billboard ? emitter.Billboard.sharedMaterial : ParticleMaterial(emitter));
            if (Definition.Accent) PrepareTexture(Definition.Accent.sharedMaterial);
            PrepareTexture(WeaponTrail ? WeaponTrail.sharedMaterial : TrailMaterial);
            if (!Model) return;
            foreach (var renderer in Model.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                    PrepareTexture(MeshMaterial(material));
        }

        static void PrepareTexture(Material material)
        {
            if (material && material.HasProperty("_MainTex")) _ = material.mainTexture;
        }

        internal Material MeshMaterial(Material source)
        {
            if (!source) return null;
            var name = source.name.Replace(" (Instance)", "");
            var replacement = Definition.MeshMaterials.FirstOrDefault(m => m.SourceName == name)?.Material;
            return replacement ? replacement : source;
        }
        internal static void Release(Object item){if(!item)return;if(Application.isPlaying)Object.Destroy(item);else Object.DestroyImmediate(item);}
        public void Dispose() { }
    }
}
