using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor.AddressableAssets;
using FFOne.Content;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class ContentOwnershipTests
    {
        [Test]
        public void NpcModelsPrefabsAndOverridesUseTheSameName()
        {
            const string root = "Assets/FFOne/Content/Characters/NPCs";
            foreach (string directory in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(directory);
                if (name == "Textures") continue;
                Assert.That(name, Does.Match(@"^npc_[a-z0-9]+(_[a-z0-9]+)*$"));
                foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetExtension(file) is not (".glb" or ".prefab" or ".overrideController")) continue;
                    string expected = file.EndsWith(".collision.glb") || file.EndsWith(".collision.prefab")
                        ? name + ".collision" : name;
                    Assert.That(Path.GetFileNameWithoutExtension(file), Is.EqualTo(expected), file);
                }
            }
        }

        [TestCase("npc_pickup_truck")]
        [TestCase("npc_passenger_car")]
        [TestCase("npc_nano_station")]
        public void NpcCollisionPrefabsKeepTheOriginalMesh(string name)
        {
            string directory = "Assets/FFOne/Content/Characters/NPCs/" + name;
            string source = $"{directory}/Models/{name}.collision.glb";
            Assert.That(GlbPrefabAuthoring.Preflight(source).AlreadyPublished, Is.True);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{directory}/Prefabs/{name}.collision.prefab");
            var mesh = prefab.GetComponentInChildren<MeshFilter>(true).sharedMesh;
            Assert.That(mesh, Is.Not.Null);
            Assert.That(mesh.vertexCount, Is.Positive);
            Assert.That(AssetDatabase.GetAssetPath(mesh), Is.EqualTo(source));
        }

        [TestCase("npc_dexter", "npc_dexter2", "npc_dexter")]
        [TestCase("t_dexterpistol", "npc_dexter2_pistol", "npc_dexter_pistol")]
        public void PreviousDexterRoutesUseTheSelectedModel(string original, string selected, string name)
        {
            string source = $"characters/npcs/{original}/{original}";
            string target = $"characters/npcs/{selected}/{selected}";
            var prefab = NativeModelAssets.Load(target);
            Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"Assets/FFOne/Content/Characters/NPCs/{name}/Prefabs/{name}.prefab"));
            Assert.That(NativeModelAssets.Load(source), Is.SameAs(prefab));
            Assert.That(GlbPrefabAuthoring.Preflight("Assets/Resources/" + source + ".glb").AlreadyPublished, Is.True);
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var bindings = ContentPaths.Entries.Where(e => e.addressAlias && e.glbLocalId == 0 &&
                e.old.Contains("/characters/npcs/" + original + "/")).ToArray();
            Assert.That(bindings, Is.Not.Empty);
            foreach (var binding in bindings)
            {
                string key = binding.PreviousModelAddress ?? ContentPaths.Resource(binding.old);
                Assert.That(ContentPaths.ResourcePath(key), Is.EqualTo(binding.path));
                Assert.That(settings.FindAssetEntry(binding.guid).labels, Does.Contain(key));
            }
        }

        [TestCase(728, "npc_dexter")]
        [TestCase(2668, "npc_dexter_pistol")]
        [TestCase(2902, "npc_dexter_sword")]
        [TestCase(3342, "npc_dexter_avatar")]
        [TestCase(749, "npc_kevin")]
        [TestCase(3458, "npc_kevin_blue_shirt")]
        [TestCase(733, "npc_vilgax")]
        [TestCase(3449, "npc_vilgax_sword")]
        public void NpcVariantsKeepTheirPublishedAppearance(int type, string name)
        {
            var model = FFOne.World.WorldNpcCatalog.Load().Find(type).Model;
            var prefab = NativeModelAssets.Load(model);
            string directory = "Assets/FFOne/Content/Characters/NPCs/" + name;
            Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"{directory}/Prefabs/{name}.prefab"));
            var controller = prefab.GetComponentInChildren<Animator>(true).runtimeAnimatorController as AnimatorOverrideController;
            Assert.That(AssetDatabase.GetAssetPath(controller), Is.EqualTo($"{directory}/Animation/{name}.overrideController"));
            Assert.That(AssetDatabase.GetAssetPath(controller["Motion.Rest"]), Is.EqualTo($"{directory}/Models/{name}.glb"));
        }

        [Test]
        public void BelladonnaVariantsShareMaterialsAndKeepTheirOwnMotions()
        {
            const string folder = "Assets/FFOne/Content/Characters/Fusions/fusion_belladonna";
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var shared = Directory.GetFiles(folder + "/Materials", "*.mat")
                .Select(path => AssetDatabase.LoadAssetAtPath<Material>(path.Replace('\\', '/'))).ToArray();
            Assert.That(shared, Has.Length.EqualTo(3));
            Assert.That(shared, Has.None.Null);

            foreach (var (family, model) in new[]
            {
                ("fusion_belladonna", "fusion_butterdonna"),
                ("fusion_belladonnaphase1", "fusion_butterdonnaPhase1"),
                ("fusion_belladonnashield", "fusion_butterdonnaShield")
            })
            {
                string key = $"characters/fusions/{family}/{model}";
                var prefab = NativeModelAssets.Load(key);
                Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"{folder}/Prefabs/{model}.prefab"));
                var materials = prefab.GetComponentsInChildren<Renderer>(true)
                    .SelectMany(renderer => renderer.sharedMaterials).Distinct().ToArray();
                Assert.That(materials, Is.EquivalentTo(shared), key);
                foreach (var material in shared)
                {
                    string path = AssetDatabase.GetAssetPath(material);
                    string address = $"NativeEditable/{key}/{Path.GetFileNameWithoutExtension(path)}";
                    var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
                    Assert.That(entry.labels.Append(entry.address), Does.Contain(address));
                    Assert.That(ContentAssets.Load<Material>(address), Is.SameAs(material));
                }

                var controller = prefab.GetComponentInChildren<Animator>(true).runtimeAnimatorController as AnimatorOverrideController;
                Assert.That(AssetDatabase.GetAssetPath(controller), Is.EqualTo($"{folder}/Animation/{family}.overrideController"));
                string source = $"{folder}/Models/{model}.glb";
                Assert.That(AssetDatabase.GetAssetPath(controller["Motion.Rest"]), Is.EqualTo(source));
                Assert.That(GlbPrefabAuthoring.Preflight("Assets/Resources/" + key + ".glb").AlreadyPublished, Is.True);
            }
        }

        [Test]
        public void CollectibleVariantsShareGeometryAndKeepTheirTexturesAndAnimations()
        {
            const string root = "Assets/FFOne/Content/Characters/Collectibles";
            string model = Directory.GetFiles(root, "shineni_*.glb", SearchOption.AllDirectories).Single().Replace('\\', '/');
            Assert.That(model, Is.EqualTo(root + "/Models/shineni_Item.glb"));
            Assert.That(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories).Length, Is.EqualTo(4));
            var shared = AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>().Single();
            Assert.That(shared.name, Is.EqualTo("stand1"));
            Assert.That(shared.frameRate, Is.EqualTo(30));
            Assert.That(shared.wrapMode, Is.EqualTo(WrapMode.Loop));
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(model);
            Assert.That(mesh, Is.Not.Null);
            foreach (var (name, texture) in new[] { ("shineni_Item", "shineni_a"), ("shineni_buff", "shineni_b"),
                         ("shineni_challenge", "shineni_c"), ("shineni_secret", "shineni_d") })
            {
                string key = $"characters/shinies/{name}/{name}";
                string source = $"Assets/Resources/{key}.glb";
                Assert.That(ContentPaths.Resolve(source), Is.EqualTo(model));
                Assert.That(GlbPrefabAuthoring.Preflight(source).AlreadyPublished, Is.True, key);
                var prefab = NativeModelAssets.Load(key);
                Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"{root}/Prefabs/{name}.prefab"));
                var renderer = prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
                Assert.That(renderer.sharedMesh, Is.EqualTo(mesh), key);
                Assert.That(AssetDatabase.GetAssetPath(renderer.sharedMaterial.GetTexture("_MainTex")),
                    Is.EqualTo($"{root}/Textures/{texture}.png"), key);
                var clip = prefab.GetComponent<Animation>().clip;
                Assert.That(clip, Is.EqualTo(shared), key);
                Assert.That(ContentAssets.Load<AnimationClip>($"NativeEditable/{key}/animation_-7623915522270127491"),
                    Is.EqualTo(shared), key);
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    Assert.That(AnimationUtility.GetAnimatedObject(prefab, binding), Is.Not.Null, binding.path);
            }
        }

        [Test]
        public void EmbeddedAnimationAddressesSelectThePublishedSubAsset()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var entries = ContentPaths.Entries.Where(e => !string.IsNullOrEmpty(e.glbClip)).ToArray();
            var catalog = File.ReadAllLines("Assets/FFOne/Data/Catalogs/EmbeddedAnimations.txt");
            Assert.That(catalog, Is.EquivalentTo(entries.Select(e => $"{ContentPaths.Resource(e.old)}\t{e.guid}\t{e.glbClip}")));
            var model = entries.GroupBy(e => e.guid).OrderByDescending(group => group.Count()).First();
            Assert.That(model.Select(e => e.glbClip).Distinct().Count(), Is.GreaterThan(1));
            Assert.That(settings.FindAssetEntry(model.Key).address, Is.EqualTo("ffone/" + model.Key));
            foreach (var entry in model)
            {
                var clip = ContentAssets.Load<AnimationClip>(ContentPaths.Resource(entry.old));
                Assert.That(clip.name, Is.EqualTo(entry.glbClip), entry.old);
                bool playerMotion = entry.old.StartsWith("Assets/Resources/characters/player/shared/animation/", System.StringComparison.Ordinal);
                Assert.That(clip.frameRate, Is.EqualTo(playerMotion && clip.name == "bind-pose" ? 60 : 30), entry.old);
                Assert.That(clip.legacy, Is.EqualTo(!playerMotion), entry.old);
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out string guid, out long id), Is.True);
                Assert.That((guid, id), Is.EqualTo((entry.guid, entry.glbLocalId)), entry.old);
            }
        }

        [Test]
        public void MovedAssetsKeepGuidsAndBothHistoricalPathFormsResolve()
        {
            var plan=JObject.Parse(File.ReadAllText("Tools/ContentMigration/ownership-plan.json"));
            var linked = ContentPaths.Entries.Where(e => e.glbLocalId != 0 && !e.addressAlias)
                .ToDictionary(e => e.previousGuid);
            var aliases = ContentPaths.Entries.Where(e => e.addressAlias && e.glbLocalId == 0)
                .ToDictionary(e => e.old);
            using var sha = SHA256.Create();
            foreach(var move in plan["moves"])
            {
                string path=AssetDatabase.GUIDToAssetPath((string)move["guid"]),old=(string)move["old"],previous=(string)move["from"];
                if (linked.TryGetValue((string)move["guid"], out var subAsset))
                {
                    // Unity caches deleted GUID paths until the editor is restarted.
                    Assert.That(File.Exists(path), Is.False, path);
                    path = ContentPaths.CurrentPath(subAsset);
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(subAsset.guid));
                    Assert.That(AssetDatabase.LoadAllAssetsAtPath(path).Any(m =>
                        (string.IsNullOrEmpty(subAsset.glbClip) ? m is Mesh : m is AnimationClip && m.name == subAsset.glbClip) &&
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string guid, out long id) &&
                        guid == subAsset.guid && id == subAsset.glbLocalId), Is.True, old);
                    Assert.That(ContentPaths.Resolve(ContentPaths.Legacy(path)), Is.EqualTo(path));
                }
                else if (aliases.TryGetValue(old, out var alias))
                {
                    path = ContentPaths.CurrentPath(alias);
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(alias.guid), old);
                    using var stream = File.OpenRead(path);
                    string digest = System.BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    Assert.That(digest, Is.EqualTo((string)move["sha256"]), old);
                    Assert.That(ContentPaths.Resolve(ContentPaths.Legacy(path)), Is.EqualTo(path));
                }
                else
                {
                    Assert.That(AssetDatabase.AssetPathToGUID(path),Is.EqualTo((string)move["guid"]),path);
                    Assert.That(ContentPaths.Legacy(path),Is.EqualTo(old),path);
                }
                Assert.That(ContentPaths.Resolve((string)move["to"]),Is.EqualTo(path),"Subsequent move alias");
                Assert.That(ContentPaths.Resolve(old),Is.EqualTo(path),old);
                Assert.That(ContentPaths.Resolve(previous),Is.EqualTo(path),previous);
            }
        }
        [Test]
        public void AllNanoModelsRemainLoadableUnderTheirStableIdentities()
        {
            var models=ContentPaths.Entries.Where(e=>e.old.EndsWith(".glb") &&
                (e.old.StartsWith("Assets/Resources/characters/nanos/") || e.old.StartsWith("Assets/Resources/characters/nano/"))).ToArray();
            Assert.That(models.Length,Is.EqualTo(69));
            foreach(var entry in models)
            {
                string path=ContentPaths.CurrentPath(entry);
                Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(path),Is.Not.Null,path);
                Assert.That(NativeModelAssets.Load(ContentPaths.Resource(entry.old)),Is.Not.Null,entry.old);
            }
            Assert.That(Directory.GetDirectories("Assets/FFOne/Content/Characters/Nanos").Length,Is.EqualTo(68));
            Assert.That(Directory.Exists("Assets/FFOne/Content/Characters/Nanos/Appearances"),Is.False);
        }
        [Test]
        public void NewGeneratedImportsHaveAnUnambiguousStagingIdentity()
        {
            foreach(string original in new[]{"Assets/Generated/WorldTerrainShared/Mesh_new.asset","Assets/Generated/WorldModelTextures/new.asset",
                "Assets/Resources/Environment/Shared/Meshes/new.asset","Assets/Resources/Environment/Shared/Materials/new.mat"})
            {
                string physical=ContentPaths.Resolve(original);
                Assert.That(physical,Does.StartWith("Assets/FFOne/Content/Incoming/"));
                Assert.That(ContentPaths.Legacy(physical),Is.EqualTo(original));
            }
        }
        [Test]
        public void NoGenericSharedFoldersRemainInThePlayableContentLibrary()
        {
            var shared=Directory.GetDirectories("Assets/FFOne/Content","*",SearchOption.AllDirectories)
                .Where(p=>string.Equals(Path.GetFileName(p),"shared",System.StringComparison.OrdinalIgnoreCase)).ToArray();
            // The converted artwork referenced by both UXML and USS has an explicit bundle owner.
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            foreach (string folder in shared)
            {
                Assert.That(folder.Replace('\\', '/'), Is.EqualTo("Assets/FFOne/Content/UI/Artwork/en/shared"));
                Assert.That(Directory.GetDirectories(folder), Is.Empty);
                foreach (string file in Directory.GetFiles(folder).Where(p => !p.EndsWith(".meta")))
                {
                    Assert.That(Path.GetFileName(file), Does.Match(@"^[a-f0-9]{24}\.png$"));
                    string guid = AssetDatabase.AssetPathToGUID(file.Replace('\\', '/'));
                    var entry = settings.FindAssetEntry(guid);
                    Assert.That(entry, Is.Not.Null, file);
                    Assert.That(entry.address, Is.EqualTo("ffone/" + guid), file);
                    Assert.That(entry.parentGroup.Name, Is.EqualTo("UI-Artwork-Retrobution"), file);
                }
            }
        }
    }
}
