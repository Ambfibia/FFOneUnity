using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Editor
{
    internal static class ForgeMaterials
    {
        internal static void Configure(GameObject instance, string modelPath, string owner, JObject document, List<string> created)
        {
            var materials = new Dictionary<Material, Material>();
            var definitions = document["materials"] as JArray ?? new JArray();
            var maps = new Dictionary<int, Texture2D>();
            string stem = Path.GetFileNameWithoutExtension(modelPath);
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                {
                    var source = slots[i];
                    if (!source) throw new InvalidDataException($"Missing material on {renderer.name} in {modelPath}");
                    if (!materials.TryGetValue(source, out var material))
                    {
                        // glTFast keeps glTF material names but AssetDatabase sub-assets
                        // are not guaranteed to be enumerated in glTF index order.
                        var matches = definitions.Where(m => (string)m["name"] == source.name).ToArray();
                        if (matches.Length > 1)
                            throw new InvalidDataException($"Ambiguous material {source.name} in {modelPath}");
                        var definition = matches.SingleOrDefault();
                        int index = definition != null ? definitions.IndexOf(definition) : definitions.Count + materials.Count;
                        string suffix = index == 0 ? "" : $"_{index + 1:00}";
                        string path = $"{owner}/Materials/{stem}{suffix}.mat";
                        material = AssetDatabase.LoadAssetAtPath<Material>(path);
                        if (!material)
                        {
                            if (File.Exists(path)) throw new InvalidDataException("Unreadable material " + path);
                            material = Create(source, definition, owner, Resolve);
                            try
                            {
                                AssetDatabase.CreateAsset(material, path);
                                if (!AssetDatabase.Contains(material)) throw new IOException("Could not save " + path);
                                created.Add(path);
                                // The avatar runtime uses the original main/sub role in this name.
                                material.name = source.name;
                                EditorUtility.SetDirty(material);
                                AssetDatabase.SaveAssetIfDirty(material);
                            }
                            finally
                            {
                                if (!AssetDatabase.Contains(material)) UnityEngine.Object.DestroyImmediate(material);
                            }
                        }
                        materials.Add(source, material);
                    }
                    slots[i] = material;
                }
                renderer.sharedMaterials = slots;
            }

            Texture2D Resolve(int texture)
            {
                if (!maps.TryGetValue(texture, out var result))
                {
                    int image = (int)document["textures"][texture]["source"];
                    result = LoadTexture(document["images"][image], image, modelPath, owner);
                    maps.Add(texture, result);
                }
                return result;
            }
        }

        static Texture2D LoadTexture(JToken image, int index, string modelPath, string owner)
        {
            if ((string)image["uri"] is string uri && !uri.StartsWith("data:", StringComparison.Ordinal))
            {
                string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(modelPath), Uri.UnescapeDataString(uri)));
                string relative = Path.GetRelativePath(Application.dataPath, path).Replace('\\', '/');
                if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                    throw new InvalidDataException("Texture path outside Assets in " + modelPath);
                return RequiredTexture("Assets/" + relative);
            }
            string imageName = (string)image["name"];
            // Secondary XDT maps are embedded without an original glTF URI.
            if (imageName?.StartsWith("FFOne_", StringComparison.Ordinal) == true)
            {
                string stem = imageName.Substring("FFOne_".Length);
                string directory = owner + "/Textures";
                if (stem.Length > 0 && stem.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && Directory.Exists(directory))
                {
                    foreach (string extension in new[] { ".asset", ".png" })
                    {
                        string path = directory + "/" + stem + extension;
                        if (File.Exists(path)) return RequiredTexture(path);
                    }
                    string[] variants = Directory.GetFiles(directory, stem + "_*.png");
                    if (variants.Length == 1) return RequiredTexture(variants[0].Replace('\\', '/'));
                }
            }
            var extras = image["extras"];
            string file = Path.GetFileName((string)extras?["ffoneSourceUri"] ?? (string)extras?["ffone"]?["uri"]);
            if (!string.IsNullOrEmpty(file))
            {
                string local = $"{owner}/Textures/{file}";
                if (File.Exists(local)) return RequiredTexture(local);
                // FusionForge omits a shared PNG only if a matching original
                // or numbered variant is already present in an ancestor.
                string digest = (string)extras?["ffone"]?["mipLevels"]?.First?["pngSha256"];
                if (!string.IsNullOrEmpty(digest))
                {
                    string prefix = Path.GetFileNameWithoutExtension(file) + "_variant_";
                    for (string parent = Parent(owner); parent != "Assets" && !string.IsNullOrEmpty(parent); parent = Parent(parent))
                    {
                        string folder = parent + "/Textures";
                        if (!Directory.Exists(folder)) continue;
                        foreach (var path in Directory.EnumerateFiles(folder, "*.png").OrderBy(p => p, StringComparer.Ordinal))
                        {
                            string name = Path.GetFileName(path);
                            if (!name.Equals(file, StringComparison.OrdinalIgnoreCase) &&
                                !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                            using var hash = SHA256.Create();
                            using var stream = File.OpenRead(path);
                            string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
                            if (actual.Equals(digest, StringComparison.OrdinalIgnoreCase))
                                return RequiredTexture(path.Replace('\\', '/'));
                        }
                    }
                }
            }
            // A standalone GLB may only have its embedded copies. glTFast
            // names texture sub-assets after the image rather than the sampler.
            if (string.IsNullOrEmpty(imageName)) imageName = $"image_{index}";
            var embedded = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<Texture2D>()
                .Where(t => t.name == imageName).ToArray();
            if (embedded.Length != 1) throw new FileNotFoundException($"Cannot resolve texture {imageName} in {modelPath}");
            return embedded[0];
        }

        static string Parent(string path) => Path.GetDirectoryName(path)?.Replace('\\', '/');

        static Texture2D RequiredTexture(string path)
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (!texture) throw new FileNotFoundException("Missing imported texture " + path, path);
            return texture;
        }

        static Material Create(Material source, JToken definition, string owner, Func<int, Texture2D> resolve)
        {
            var data = definition?["extras"]?["ffone"];
            string shader = (string)data?["legacyShaderName"] ?? (string)data?["declaredShaderName"] ?? "";
            bool toon = shader.Contains("ToonShading", StringComparison.OrdinalIgnoreCase);
            bool matter = shader.Contains("FusionMatter", StringComparison.OrdinalIgnoreCase);
            bool fusion = shader.Contains("FusionEffect", StringComparison.OrdinalIgnoreCase);
            bool particle = shader.StartsWith("particle", StringComparison.OrdinalIgnoreCase);
            bool normal = shader.StartsWith("normal", StringComparison.OrdinalIgnoreCase);
            var pass = data?["passes"]?.First;
            if (pass == null || !(toon || normal || fusion || matter || particle))
                return new Material(source);

            bool cutout = normal && data["passes"].Count() == 2 && (bool?)pass["zWrite"] == true &&
                (bool?)data["passes"][1]["zWrite"] == false;
            bool world = cutout || (normal && !owner.Contains("/Characters/", StringComparison.Ordinal));
            string shaderName = world ? "NativeWorld" : "NativeToon";
            var native = AssetDatabase.LoadAssetAtPath<Shader>($"Assets/Rendering/Shaders/{shaderName}.shader");
            if (!native) throw new FileNotFoundException(shaderName + ".shader");
            var material = new Material(native) { name = source.name, enableInstancing = true };
            try
            {
                foreach (var color in data["colors"] ?? new JArray())
                {
                    string name = (string)color["name"];
                    if (particle && name == "_TintColor") name = "_ParticleTint";
                    if (material.HasProperty(name)) material.SetVector(name, Vector(color["value"]));
                }
                foreach (var scalar in data["floats"] ?? new JArray())
                {
                    string name = (string)scalar["name"];
                    if (material.HasProperty(name)) material.SetFloat(name, (float)scalar["value"]);
                }
                foreach (var binding in data["textureBindings"] ?? new JArray())
                {
                    if ((bool?)binding["ignoredStaleShaderBinding"] == true) continue;
                    string slot = (string)binding["slot"];
                    if ((int?)binding["texture"] is int texture)
                    {
                        if (!material.HasProperty(slot))
                            throw new InvalidDataException($"Unsupported map {slot} on {source.name}");
                        material.SetTexture(slot, resolve(texture));
                    }
                    if (!material.HasProperty(slot)) continue;
                    if (binding["scale"] != null) material.SetTextureScale(slot, Vector(binding["scale"]));
                    if (binding["offset"] != null) material.SetTextureOffset(slot, Vector(binding["offset"]));
                    if (slot != "_MainTex") continue;
                    material.SetFloat("_MainTexRotation", (float?)binding["rotation"] ?? 0);
                    if (binding["pivot"] != null) material.SetVector("_MainTexPivot", Vector(binding["pivot"]));
                }
                if ((int?)definition["pbrMetallicRoughness"]?["baseColorTexture"]?["index"] is int main)
                {
                    // XDT can replace an already textured donor. Effect passes
                    // keep their separate native light and matter bindings.
                    string imageName = (string)definition.Root["textures"]?[main]?["name"];
                    bool overrideMap = (toon || normal) && imageName?.StartsWith("FFOne_", StringComparison.Ordinal) == true;
                    if (!material.mainTexture || overrideMap) material.mainTexture = resolve(main);
                }

                if (!world)
                {
                    material.SetFloat("_Comic", toon ? 1 : 0);
                    material.SetFloat("_Toon", toon ? 1 : 0);
                    material.SetFloat("_ParticleCard", particle ? 1 : 0);
                    material.SetFloat("_FusionMatter", matter ? 1 : 0);
                    material.SetFloat("_FusionEffect", fusion ? 1 : 0);
                    if (!toon && !matter) material.SetFloat("_Outline", 0);
                }
                material.renderQueue = (int?)data["renderQueue"] ?? native.renderQueue;
                ConfigurePass(material, pass, world, cutout);
                if (fusion) material.SetFloat("_FixedFogMode", 0);
                if (normal && !world && material.HasProperty("_AmbColor"))
                {
                    Vector3 ambient = material.GetVector("_AmbColor");
                    if (ambient.sqrMagnitude > 0) material.SetFloat("_AmbientEnabled", 1);
                }
                return material;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(material);
                throw;
            }
        }

        static Vector4 Vector(JToken values) => new((float)values[0], (float)values[1],
            values.Count() > 2 ? (float)values[2] : 0, values.Count() > 3 ? (float)values[3] : 0);

        static void ConfigurePass(Material material, JToken pass, bool world, bool cutout)
        {
            var blend = pass["blend"];
            bool enabled = (bool?)blend?["enabled"] == true;
            var src = enabled ? Factor((string)blend["sourceColor"]) : BlendMode.One;
            var dst = enabled ? Factor((string)blend["destinationColor"]) : BlendMode.Zero;
            material.SetFloat("_SrcBlend", (int)src);
            material.SetFloat("_DstBlend", (int)dst);
            material.SetFloat("_ZWrite", (bool?)pass["zWrite"] == false ? 0 : 1);
            material.SetFloat("_Cull", (string)pass["cull"] switch { "off" => 0, "front" => 1, _ => 2 });
            // Native pass masks encode RGBA from the low bit. Unity uses ABGR.
            int mask = (int?)pass["colorMask"] ?? 15;
            material.SetFloat("_ColorMask", (mask & 1) << 3 | (mask & 2) << 1 | (mask & 4) >> 1 | (mask & 8) >> 3);
            material.SetFloat("_FixedFogMode", dst == BlendMode.One ? 0 : 1);
            material.SetFloat("_AmbientEnabled", src == BlendMode.One && dst == BlendMode.One ? 1 : 0);
            var alpha = pass["alphaTest"];
            bool test = !cutout && (string)alpha?["mode"] == "enabled";
            if (world)
            {
                material.SetFloat("_AlphaTest", test ? 1 : 0);
                material.SetFloat("_DepthCutout", cutout ? 1 : 0);
            }
            if (test)
            {
                var reference = alpha["reference"];
                material.SetFloat("_Cutoff", (float?)reference["resolved_value"] ?? (float?)reference["value"] ?? 0);
            }
        }

        static BlendMode Factor(string factor) => factor switch
        {
            "zero" => BlendMode.Zero,
            "one" => BlendMode.One,
            "sourceAlpha" => BlendMode.SrcAlpha,
            "oneMinusSourceAlpha" => BlendMode.OneMinusSrcAlpha,
            "sourceColor" => BlendMode.SrcColor,
            "oneMinusSourceColor" => BlendMode.OneMinusSrcColor,
            "destinationColor" => BlendMode.DstColor,
            "oneMinusDestinationColor" => BlendMode.OneMinusDstColor,
            "destinationAlpha" => BlendMode.DstAlpha,
            "oneMinusDestinationAlpha" => BlendMode.OneMinusDstAlpha,
            "sourceAlphaSaturate" => BlendMode.SrcAlphaSaturate,
            _ => throw new InvalidDataException("Unknown blend factor " + factor)
        };
    }
}
