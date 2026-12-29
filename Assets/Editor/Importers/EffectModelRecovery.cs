using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FFOne.Content;
using FFOne.Tutorial;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    // The effect tables also contain the original NIF hierarchies. They are
    // authoring inputs only. The player receives a prefab and typed dependencies.
    public static class EffectModelRecovery
    {
        public static void Publish()
        {
            int count = 0;
            string[] roots = { "Assets/VFX/Effects", "Assets/VFX/Projectiles" };
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var effect = ContentPaths.EffectPrefabAtPath(path);
                if (!effect || effect.Model || effect.Identity != $"map/shared/effects/es{effect.Id}.closure" &&
                    effect.Identity != $"map/shared/projectiles/effects/es{effect.Id}.closure") continue;
                var source = AssetDatabase.LoadAssetAtPath<NativeDataDocument>($"Assets/Data/Tables/{effect.Identity}.asset");
                if (!source) continue;
                var table = source.ToToken();
                if (table["sourceAssets"] == null) continue;
                if ((int)table["effectId"] != effect.Id) throw new InvalidDataException(path);
                var model = new EffectModel(table);
                if (!model.HasModel) continue;
                model.Publish(path);
                count++;
            }
            Debug.Log($"Recovered {count} effect models.");
        }

        sealed class EffectModel
        {
            readonly Dictionary<(int file, int id), JToken> objects;
            readonly Dictionary<int, Mesh> meshes = new();
            readonly Dictionary<int, Material> materials = new();
            readonly Dictionary<(int, int), Texture2D> textures = new();
            readonly List<(GameObject node, AnimationClip clip)> animations = new();
            readonly JToken root;
            readonly Shader shader;
            public bool HasModel => root != null;

            public EffectModel(JToken table)
            {
                // Particle-only effects may be owned by a different bundle.
                var controller = table["objects"].Select(o => o["value"]).Single(v => v["nifObject"] != null);
                if ((int)controller["nifObject"]["pathId"] == 0) return;
                // The published source list starts with the local owner,
                // followed by its external files in serialized PPtr order.
                string[] files = table["sourceAssets"].Select(s => (string)s["asset"]).ToArray();
                if ((string)table["rootAsset"] != files[0]) throw new InvalidDataException("Unexpected effect owner.");
                objects = table["objects"].ToDictionary(
                    o => (Array.IndexOf(files, (string)o["asset"]), (int)o["pathId"]), o => o["value"]);
                root = Resolve(controller["nifObject"]);
                shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Rendering/Shaders/NativeToon.shader");
                if (!shader) throw new FileNotFoundException("NativeToon.shader");
            }

            static (int, int) Key(JToken pointer) => ((int)pointer["fileId"], (int)pointer["pathId"]);
            JToken Resolve(JToken pointer) => objects[Key(pointer)];

            static JToken Component(JToken go, int type) =>
                go["m_Component"].FirstOrDefault(pair => (int)pair[0] == type)?[1];

            public void Publish(string effectPath)
            {
                var contents = PrefabUtility.LoadPrefabContents(effectPath);
                try
                {
                    var effect = contents.GetComponent<TutorialEffectPlayback>();
                    string folder = effectPath.Substring(0, effectPath.LastIndexOf('/'));
                    var prefab = PublishModel(effect.Id, folder, contents.scene);
                    effect.Model = (GameObject)PrefabUtility.InstantiatePrefab(prefab, contents.transform);
                    if (!effect.Model || !PrefabUtility.SaveAsPrefabAsset(contents, effectPath))
                        throw new IOException("Could not bind the recovered model to " + effectPath);
                }
                finally { PrefabUtility.UnloadPrefabContents(contents); }
            }

            GameObject PublishModel(int id, string folder, Scene scene)
            {
                string modelPath = $"{folder}/Models/ES{id}.asset";
                string prefabPath = $"{folder}/Prefabs/ES{id}.prefab";
                if (File.Exists(modelPath) || File.Exists(prefabPath))
                    throw new IOException($"Review the existing unbound model for ES{id} before publishing.");
                var model = ObjectFactory.CreateGameObject(scene, HideFlags.None, (string)root["m_Name"]);
                try
                {
                    Populate(root, model);
                    if (meshes.Count == 0 || !model.GetComponentInChildren<MeshRenderer>())
                        throw new InvalidDataException($"ES{id} has no drawable mesh.");

                    foreach (string subfolder in new[] { "Models", "Prefabs" })
                        if (!AssetDatabase.IsValidFolder(folder + "/" + subfolder))
                            AssetDatabase.CreateFolder(folder, subfolder);
                    // Keep the model's sub-assets together, like an imported model.
                    var main = meshes.Values.First();
                    AssetDatabase.CreateAsset(main, modelPath);
                    foreach (Object child in meshes.Values.Skip(1).Cast<Object>().Concat(textures.Values).Concat(materials.Values))
                        AssetDatabase.AddObjectToAsset(child, main);
                    foreach (var (node, clip) in animations)
                    {
                        AssetDatabase.AddObjectToAsset(clip, main);
                        var player = node.AddComponent<Animation>();
                        player.AddClip(clip, clip.name);
                        player.clip = clip;
                        player.playAutomatically = true;
                    }
                    EditorUtility.SetDirty(main);
                    AssetDatabase.SaveAssetIfDirty(main);
                    var prefab = PrefabUtility.SaveAsPrefabAsset(model, prefabPath);
                    if (!prefab) throw new IOException(prefabPath);
                    foreach (var renderer in prefab.GetComponentsInChildren<MeshRenderer>(true))
                        if (!renderer.GetComponent<MeshFilter>().sharedMesh || !renderer.sharedMaterial ||
                            !renderer.sharedMaterial.mainTexture) throw new InvalidDataException(prefabPath);
                    return prefab;
                }
                finally
                {
                    Object.DestroyImmediate(model);
                    foreach (Object asset in meshes.Values.Cast<Object>().Concat(textures.Values).Concat(materials.Values)
                        .Concat(animations.Select(a => a.clip)))
                        if (asset && !EditorUtility.IsPersistent(asset)) Object.DestroyImmediate(asset);
                }
            }

            void Populate(JToken go, GameObject instance)
            {
                JToken tr = Resolve(Component(go, 4));
                instance.transform.localPosition = Vector(tr["m_LocalPosition"]);
                instance.transform.localScale = Vector(tr["m_LocalScale"]);
                var q = tr["m_LocalRotation"];
                instance.transform.localRotation = new Quaternion((float)q["x"], (float)q["y"], (float)q["z"], (float)q["w"]);
                var animation = Component(go, 111);
                if (animation != null)
                {
                    var pointer = Resolve(animation)["m_Animation"];
                    if ((int)pointer["pathId"] != 0)
                    {
                        var clip = EffectGeometry.Animation(Resolve(pointer));
                        if (clip) animations.Add((instance, clip));
                    }
                }
                var renderer = Component(go, 23);
                if (renderer != null)
                {
                    var mesh = Resolve(Component(go, 33))["m_Mesh"];
                    int id = (int)mesh["pathId"];
                    if (!meshes.TryGetValue(id, out var geometry))
                        meshes.Add(id, geometry = EffectGeometry.Mesh(Resolve(mesh)));
                    instance.AddComponent<MeshFilter>().sharedMesh = geometry;
                    var target = instance.AddComponent<MeshRenderer>();
                    var source = Resolve(renderer);
                    target.enabled = (bool)source["m_Enabled"];
                    target.shadowCastingMode = ShadowCastingMode.Off;
                    target.receiveShadows = false;
                    target.sharedMaterial = Surface(source["m_Materials"].Single());
                }
                // In this version of the bundle every template node is inactive,
                // including its transform children. Only instantiate the model tree.
                foreach (var child in tr["m_Children"])
                {
                    var node = Resolve(Resolve(child)["m_GameObject"]);
                    var item = ObjectFactory.CreateGameObject(instance.scene, HideFlags.None, (string)node["m_Name"]);
                    item.transform.SetParent(instance.transform, false);
                    Populate(node, item);
                }
            }

            static Vector3 Vector(JToken value) => new((float)value["x"], (float)value["y"], (float?)value["z"] ?? 0);

            Texture2D Texture(JToken pointer)
            {
                var key = Key(pointer);
                if (textures.TryGetValue(key, out var texture)) return texture;
                var data = Resolve(pointer);
                var settings = data["m_TextureSettings"];
                texture = new Texture2D((int)data["m_Width"], (int)data["m_Height"],
                    (TextureFormat)(int)data["m_TextureFormat"], (bool)data["m_MipMap"], false)
                {
                    name = (string)data["m_Name"],
                    wrapMode = (TextureWrapMode)(int)settings["m_WrapMode"],
                    filterMode = (FilterMode)(int)settings["m_FilterMode"],
                    anisoLevel = (int)settings["m_Aniso"],
                    mipMapBias = (float)settings["m_MipBias"]
                };
                textures.Add(key, texture);
                texture.LoadRawTextureData(Convert.FromBase64String((string)data["image data"]["base64"]));
                texture.Apply(false, true);
                return texture;
            }

            Material Surface(JToken pointer)
            {
                int id = (int)pointer["pathId"];
                if (materials.TryGetValue(id, out var cached)) return cached;
                var data = Resolve(pointer);
                var properties = data["m_SavedProperties"];
                var env = properties["m_TexEnvs"].Single(p => (string)p[0]["name"] == "_MainTex")[1];
                string source = (string)Resolve(data["m_Shader"])["m_Script"];
                var blend = Regex.Match(source, @"\bBlend\s+(\w+)\s+(\w+)");
                var queue = Regex.Match(source, @"Transparent([+-]\d+)?");
                if (!queue.Success || !blend.Success) throw new InvalidDataException((string)data["m_Name"]);
                var material = new Material(shader)
                {
                    name = (string)data["m_Name"],
                    mainTexture = Texture(env["m_Texture"]),
                    mainTextureScale = Vector(env["m_Scale"]),
                    mainTextureOffset = Vector(env["m_Offset"]),
                    enableInstancing = true,
                    renderQueue = (int)RenderQueue.Transparent + (queue.Groups[1].Success ? int.Parse(queue.Groups[1].Value) : 0)
                };
                materials.Add(id, material);
                foreach (var pair in properties["m_Colors"])
                {
                    string name = (string)pair[0]["name"];
                    JToken color = pair[1];
                    if (material.HasProperty(name)) material.SetVector(name, new Vector4(
                        (float)color["r"], (float)color["g"], (float)color["b"], (float)color["a"]));
                }
                material.SetFloat("_MainTexRotation", (float)env["m_Rotation"]);
                material.SetVector("_MainTexPivot", Vector(env["m_Pivot"]));
                var ramp = properties["m_TexEnvs"].FirstOrDefault(p => (string)p[0]["name"] == "_ShaderMap")?[1]["m_Texture"];
                bool toon = ramp != null && (int)ramp["pathId"] != 0;
                if (toon)
                {
                    material.SetTexture("_ShaderMap", Texture(ramp));
                    foreach (var pair in properties["m_Floats"])
                    {
                        string name = (string)pair[0]["name"];
                        if (material.HasProperty(name)) material.SetFloat(name, (float)pair[1]);
                    }
                }
                else
                {
                    material.SetFloat("_Comic", 0);
                    material.SetFloat("_Toon", 0);
                    material.SetFloat("_Outline", 0);
                }
                if (source.StartsWith("Shader \"particle_", StringComparison.OrdinalIgnoreCase))
                {
                    var tint = properties["m_Colors"].Single(p => (string)p[0]["name"] == "_TintColor")[1];
                    material.SetFloat("_ParticleCard", 1);
                    material.SetVector("_ParticleTint", new Vector4((float)tint["r"], (float)tint["g"],
                        (float)tint["b"], (float)tint["a"]));
                }
                material.SetFloat("_AmbientEnabled", 1);
                material.SetFloat("_VertexColorAD", source.Contains("ColorMaterial AmbientAndDiffuse") ? 1 : 0);
                var src = Enum.Parse<BlendMode>(blend.Groups[1].Value);
                var dst = Enum.Parse<BlendMode>(blend.Groups[2].Value);
                material.SetFloat("_SrcBlend", (int)src);
                material.SetFloat("_DstBlend", (int)dst);
                material.SetFloat("_Cull", Regex.IsMatch(source, @"\bCull\s+Off") ? 0 : 2);
                material.SetFloat("_ZWrite", !toon && Regex.IsMatch(source, @"\bZWrite\s+Off") ? 0 : 1);
                material.SetFloat("_ColorMask", Regex.IsMatch(source, @"\bColorMask\s+RGB\b") ? 14 : 15);
                material.SetFloat("_FixedFogMode", source.Contains("Mode Off") ? 0 : dst == BlendMode.One ? 2 : 1);
                if (source.Contains("Alphatest Greater"))
                    material.SetFloat("_Cutoff", (float?)properties["m_Floats"].FirstOrDefault(p => (string)p[0]["name"] == "_Cutoff")?[1] ?? 0);
                return material;
            }
        }
    }
}
