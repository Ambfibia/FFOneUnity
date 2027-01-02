using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using UnityEngine;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialEffectPlayback : MonoBehaviour
    {
        [HideInInspector] public string Identity, SourceHash, ModelPath;
        public int Id;
        public GameObject Model;
        public Renderer Accent, WeaponTrail;
        public bool DisableUpdate = true;
        public float MaximumTimer = -1, LongestLifetime;
        public NativeWorldParticleDefinition[] ElementParticles = Array.Empty<NativeWorldParticleDefinition>();
        public EffectEmitterBinding[] Emitters = Array.Empty<EffectEmitterBinding>();
        public NativeEffectFloatCurve[] FloatCurves = Array.Empty<NativeEffectFloatCurve>();
        public NativeEffectMeshMaterial[] MeshMaterials = Array.Empty<NativeEffectMeshMaterial>();
        public Material WorldTrailMaterial, TutorialTrailMaterial;
        public int TrailLength;
        public float TrailHeight, TrailStep;
        public string Address => Identity?.StartsWith("vfx/", StringComparison.Ordinal) == true
            ? Identity
            : EffectPrefabs.Resource(Id, Identity?.StartsWith("map/shared/projectiles/", StringComparison.Ordinal) == true);

        internal const int WarpEffect = 394;
        internal const float WarpDuration = 1.5f;
        internal static float WarpFade(float elapsed) => Mathf.InverseLerp(1, WarpDuration, elapsed);

        static readonly int PaletteTint = Shader.PropertyToID("_Color");
        static readonly int PaletteEmission = Shader.PropertyToID("_Emission");
        sealed class Emitter
        {
            internal ParticleSystem System;
            internal Transform Transform;
            internal NativeEffectKey[] Keys;
            internal bool AttachedCard, Emitting;
        }
        sealed class MaterialCurve { internal Material Material; internal string Property; internal AnimationCurve Curve; }
        TutorialEffectAssets assets;
        readonly List<Emitter> emitters = new List<Emitter>();
        readonly List<MaterialCurve> curves = new List<MaterialCurve>();
        readonly List<Transform> cameraBillboards = new List<Transform>();
        readonly List<Transform> uprightBillboards = new List<Transform>();
        Camera view;
        NativeWoundTrail trail;
        internal NativeWoundTrail Trail => trail;
        float age, scale, materialDuration;

        void Start()
        {
            // Prefabs placed directly in a scene have no gameplay spawner to supply a view.
            if (assets != null) return;
            if (GetComponentInParent<WorldSceneEffect>())
            {
                // Environment elements use the prefab's tutorial pass and inherit the socket scale.
                Initialize(TutorialEffectAssets.FromDefinition(this, defaultModel: true),
                    Mathf.Abs(transform.lossyScale.x), WorldStreamer.ViewFor(gameObject.scene));
                return;
            }
            bool world = !Address.StartsWith("vfx/vehicles/", StringComparison.Ordinal);
            Initialize(TutorialEffectAssets.FromDefinition(this, worldShader: world, defaultModel: true), 1, Camera.main);
        }

        internal void Initialize(TutorialEffectAssets definition, float effectScale, Camera camera,
            bool scaleMesh = false, bool pickup = false)
        {
            GeneratedRenderResources resources = null;
            Material CopyMaterial(Material source)
            {
                if (!resources) resources = GeneratedRenderResources.For(gameObject);
                return resources.Own(new Material(source));
            }

            assets = definition; scale = effectScale; view = camera;
            if (scaleMesh && Accent) Accent.transform.localScale *= effectScale;
            // Some tutorial cues only use the particle layers of a world effect.
            if (Model && !assets.Model) Model.SetActive(false);
            if (assets.Model)
            {
                if (scaleMesh) Model.transform.localScale *= effectScale;
                if (pickup)
                    foreach (var node in Model.GetComponentsInChildren<Transform>(true))
                        if (node.name.Contains("BillboardCamera", StringComparison.Ordinal)) cameraBillboards.Add(node);
                // The cave collapse and Nano reveal are single events. Holding the
                // last sample avoids resetting their transforms before scene cleanup.
                var wrap = assets.Id is 705 or 771 ? WrapMode.ClampForever : WrapMode.Loop;
                foreach (var animation in Model.GetComponentsInChildren<Animation>(true))
                {
                    animation.wrapMode = wrap;
                    foreach (AnimationState clip in animation)
                    {
                        clip.wrapMode = wrap;
                        if (clip.name == "nif-default" || !animation.clip && assets.Id is 865 or 866) animation.clip = clip.clip;
                    }
                    if (timelineStage) animation.enabled = false;
                    else if (animation.clip) animation.Play();
                }
                foreach (var renderer in Model.GetComponentsInChildren<Renderer>(true))
                {
                    var replacements = renderer.sharedMaterials.Select(assets.MeshMaterial).ToArray();
                    for (int index=0;index<replacements.Length;index++)
                    {
                        var material=replacements[index]; if(!material)continue;
                        var applicable=assets.FloatCurves.Where(source=>{
                            string node=source.Path?.Split('/').Last();
                            for(var current=renderer.transform;current!=null&&current!=transform;current=current.parent)
                                if(current.name==node)return true;
                            return false;
                        }).Where(source=>source.Curve.length>0).ToArray();
                        if(applicable.Length==0)continue;
                        material = CopyMaterial(material);
                        replacements[index] = material;
                        foreach(var source in applicable)
                        {
                            curves.Add(new MaterialCurve {Material=material,Property=source.Attribute,Curve=source.Curve});
                            materialDuration=Mathf.Max(materialDuration,source.Curve.keys[source.Curve.length-1].time);
                        }
                    }
                    renderer.sharedMaterials=replacements;
                    if (assets.Id is 865 or 866)
                    {
                        var palette = new MaterialPropertyBlock();
                        renderer.GetPropertyBlock(palette);
                        palette.SetVector(PaletteTint, new Vector4(.77f, .58f, .08f, 1));
                        palette.SetVector(PaletteEmission, new Vector4(.43f, .32f, .035f, 1));
                        renderer.SetPropertyBlock(palette);
                    }
                }
            }
            foreach (var binding in Emitters)
            {
                var system = binding.System;
                if (binding.Billboard)
                {
                    bool supported = binding.Billboard.sharedMaterial.shader.isSupported;
                    binding.Billboard.gameObject.SetActive(supported);
                    system.gameObject.SetActive(!supported);
                    if (supported)
                    {
                        var portrait = binding.Billboard.transform;
                        if (scaleMesh) portrait.localScale *= effectScale;
                        uprightBillboards.Add(portrait);
                        continue;
                    }
                }
                var material = assets.ParticleMaterial(binding);
                if (!assets.WorldShader && assets.Id is 750 or WarpEffect)
                {
                    material = CopyMaterial(material);
                    if (assets.Id == 750)
                    {
                        // Both flares belong in the world. The player and ledges occlude them.
                        material.SetColor("_TintColor", new Color(.55f, .9f, 1, .5f));
                        material.SetFloat("_LegacyAccumulationGain", 5);
                    }
                    else
                    {
                        // The departure flash starts inside the avatar.
                        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Overlay;
                        material.SetInt("_DepthTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                        material.SetFloat("_LegacyAccumulationGain", 2);
                    }
                }
                if (assets.Id == 769)
                {
                    // This opaque DXT1 debris texture otherwise multiplies the whole quad by zero.
                    material = CopyMaterial(material);
                    material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    material.SetColor("_TintColor", new Color(.5f, .5f, .5f, .1f));
                }
                bool sourceParticles = assets.Id is 4 or 366 or 710 or 774 or 767 or 743 or 800 or 653 or 372;
                // The authored gain compensates additive layers in encoded space. Preserve
                // their neutral tint instead of multiplying a converted linear tint again.
                bool gameIcon = system.name.StartsWith("game_icon_", StringComparison.Ordinal);
                // A/B/C cast warnings and projectiles share a neutral tint in the legacy gamma pass.
                bool corruption = assets.WorldShader && (assets.Id is 530 or 531 or 532 or 592 or 18 or 830 or 831);
                // The Run power and both recall states use the same encoded
                // neutral tint as service icons. A linear half-grey dims them twice.
                bool worldMarker = assets.WorldShader && assets.Id is 63 or 368 or 446 or RecallPointPresentation.SelectedEffect;
                bool encodedTint = sourceParticles || gameIcon || corruption || worldMarker ||
                    binding.TutorialMaterial &&
                    binding.TutorialMaterial.GetFloat("_LegacyAccumulationGain") > 1;
                // The defeat burst stacks many dim green sprites in the original gamma pass.
                // Linear additive blending otherwise loses the column behind the pickups.
                float burstGain = assets.Id == 372 && !assets.WorldShader ? 4 : 1;
                NativeParticleEmitter.Scale(system, scale);
                system.name = "Authored " + system.name;
                NativeParticleEmitter.ApplyMaterial(system, material, sourceParticles, encodedTint,
                    assets.WorldShader && gameIcon, burstGain);

                bool attached = system.main.simulationSpace == ParticleSystemSimulationSpace.Local &&
                    system.main.maxParticles == 1;
                if (attached)
                {
                    // A socket must have exactly one card, including the frame it expires.
                    var emission = system.emission;
                    emission.enabled = false;
                    system.Simulate(0, false, true, false);
                }
                emitters.Add(new Emitter
                {
                    System = system, Transform = system.transform, Keys = binding.Keys, AttachedCard = attached
                });
            }
            if (WeaponTrail) WeaponTrail.gameObject.SetActive(assets.WorldShader);
            if (assets.WeaponTrail)
            {
                if (WeaponTrail is LineRenderer beam)
                {
                    // U=0 is the bright tip. Keep the muzzle at its launch position
                    // while the existing projectile motor advances the tip.
                    beam.widthMultiplier *= scale;
                    beam.SetPosition(0, transform.position);
                    beam.SetPosition(1, transform.position);
                }
                else if (WeaponTrail is TrailRenderer ribbon)
                {
                    ribbon.widthMultiplier *= scale;
                    ribbon.Clear();
                    ribbon.AddPosition(transform.position);
                }
            }
            else if (assets.TrailMaterial != null)
            {
                trail = NativeWoundTrail.Create(transform, assets.TrailMaterial, assets.TrailLength,
                    assets.TrailHeight * scale, assets.TrailStep, transform.position);
                if (pickup) trail.ConfigurePickup();
            }
        }
        void LateUpdate()
        {
            if (assets == null || timelineStage) return;
            float dt = Time.deltaTime; age += dt;
            FaceCamera();
            if (!assets.DisableUpdate && assets.MaximumTimer > 0)
            {
                if (Model && age > assets.MaximumTimer) Model.SetActive(false);
                if (Accent && age > assets.MaximumTimer) Accent.gameObject.SetActive(false);
                if (age > assets.MaximumTimer + assets.LongestLifetime) { Destroy(gameObject); return; }
            }
            AnimateMaterials();
            foreach (var emitter in emitters) UpdateEmitter(emitter, dt);
            if (assets.WorldShader && WeaponTrail is LineRenderer beam) beam.SetPosition(0, transform.position);
            if (trail) trail.Advance(transform.position, age, view);
        }
        void FaceCamera()
        {
            if (!view) view = Camera.main;
            if (view)
            {
                if (assets.Id is 865 or 866)
                {
                    var toCamera = view.transform.position - transform.position;
                    toCamera.y = 0;
                    if (toCamera.sqrMagnitude > .0001f) transform.rotation = Quaternion.LookRotation(toCamera);
                }
                if (cameraBillboards.Count > 0)
                {
                    // Authored cards use +Z as their front face and cull the back face.
                    var facing = Quaternion.LookRotation(-view.transform.forward, view.transform.up);
                    foreach (var billboard in cameraBillboards) billboard.rotation = facing;
                }
                if (uprightBillboards.Count > 0)
                {
                    var forward = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up);
                    if (forward.sqrMagnitude > .00001f)
                    {
                        var facing = Quaternion.LookRotation(forward);
                        foreach (var billboard in uprightBillboards) billboard.rotation = facing;
                    }
                }
            }
        }
        void AnimateMaterials()
        {
            float time = materialDuration <= 0 ? 0 : assets.Id is 705 or 771
                ? Mathf.Min(age, materialDuration) : age % materialDuration;
            foreach (var entry in curves)
            {
                float value = entry.Curve.Evaluate(time);
                string property = entry.Property;
                if (property == "_MainTex.rotation") { entry.Material.SetFloat("_MainTexRotation", value); continue; }
                if (property.StartsWith("_MainTex.offset.", StringComparison.Ordinal))
                {
                    var offset = entry.Material.mainTextureOffset; if (property.EndsWith("x")) offset.x = value; else offset.y = value;
                    entry.Material.mainTextureOffset = offset; continue;
                }
                if (property.StartsWith("_MainTex.scale.", StringComparison.Ordinal))
                {
                    var size = entry.Material.mainTextureScale; if (property.EndsWith("x")) size.x = value; else size.y = value;
                    entry.Material.mainTextureScale = size; continue;
                }
                int separator = property.LastIndexOf('.');
                if (separator < 0) continue;
                string name = property.Substring(0, separator);
                if (!entry.Material.HasProperty(name)) continue;
                var color = entry.Material.GetColor(name);
                switch (property[property.Length - 1]) { case 'r': color.r = value; break; case 'g': color.g = value; break; case 'b': color.b = value; break; case 'a': color.a = value; break; }
                entry.Material.SetColor(name, color);
            }
        }
        void UpdateEmitter(Emitter emitter, float dt)
        {
            var system = emitter.System;
            bool emit = emitter.Keys[0].Emit;
            if (!assets.DisableUpdate)
            {
                emit = NativeParticleEmitter.Sample(emitter.Keys, age, assets.MaximumTimer, out var translation);
                emitter.Transform.localPosition = translation;
            }

            if (!emitter.AttachedCard)
            {
                // A finished one-shot must not restart while its script key stays active.
                if (emit == emitter.Emitting) return;
                emitter.Emitting = emit;
                if (emit)
                {
                    // This event runs in LateUpdate, after Unity's regular particle tick.
                    // Advance the first burst now, then resume automatic simulation.
                    if (dt > 0) system.Simulate(dt, false, true, false);
                    system.Play(false);
                }
                else system.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                return;
            }

            if (dt > 0) system.Simulate(dt, false, false, false);
            if (emit && system.particleCount == 0) system.Emit(1);
        }

        void OnDestroy()
        {
            if (trail) trail.Dispose();
        }
    }
}
