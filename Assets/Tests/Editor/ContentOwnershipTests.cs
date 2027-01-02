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
            const string root = "Assets/Characters/NPCs";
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

        [TestCase("npc_passenger_car", 2917, 2921, 226)]
        [TestCase("npc_pickup_truck", 2922, 2926, 194)]
        public void TrafficVariantsCarryBakedSolidCollisionOnTheMovingRig(string name, int first, int last, int vertices)
        {
            string directory = "Assets/Characters/NPCs/" + name;
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"{directory}/Prefabs/{name}.collision.prefab")
                .GetComponentInChildren<MeshFilter>(true).sharedMesh;
            Assert.AreEqual(vertices, original.vertexCount);
            Assert.True(original.HasPreBakeCollisionMesh(false));
            for (int type = first; type <= last; type++)
            {
                var npc = FFOne.World.WorldNpcCatalog.Load().Find(type);
                var prefab = NativeModelAssets.Load(npc.Model);
                var collider = prefab.GetComponentsInChildren<MeshCollider>(true).Single();
                Assert.AreEqual("collision", collider.name);
                Assert.AreSame(original, collider.sharedMesh);
                Assert.True(collider.enabled && !collider.isTrigger && !collider.convex);
                Assert.IsTrue(npc.AmbientOnly, "Traffic must not consume NPC interaction.");
            }
        }

        [TestCase("npc_pickup_truck")]
        [TestCase("npc_passenger_car")]
        [TestCase("npc_nano_station")]
        public void NpcCollisionPrefabsKeepTheOriginalMesh(string name)
        {
            string directory = "Assets/Characters/NPCs/" + name;
            string source = $"{directory}/Models/{name}.collision.glb";
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(source), Is.Not.Null);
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
            Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"Assets/Characters/NPCs/{name}/Prefabs/{name}.prefab"));
            Assert.That(NativeModelAssets.Load(source), Is.SameAs(prefab));
            Assert.That(ContentPaths.Resolve("Assets/Resources/" + source + ".glb"), Is.EqualTo(ContentPaths.Resolve("Assets/Resources/" + target + ".glb")));
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var bindings = ContentPaths.Entries.Where(e => e.addressAlias && e.glbLocalId == 0 &&
                e.old.Contains("/characters/npcs/" + original + "/")).ToArray();
            Assert.That(bindings, Is.Not.Empty);
            foreach (var binding in bindings)
            {
                string key = binding.PreviousGuidAddress ?? ContentPaths.Resource(binding.old);
                Assert.That(ContentPaths.ResourcePath(key), Is.EqualTo(binding.path));
                Assert.That(settings.FindAssetEntry(binding.guid).labels, Does.Contain(key));
            }
        }

        [Test]
        public void ChowderHasPlayableIdleAndWalkingClips()
        {
            var model = FFOne.World.WorldNpcCatalog.Load().Find(3148).Model;
            var rig = NativeModelAssets.Load(model).GetComponentInChildren<NativeNpcAnimator>(true);
            foreach (string motion in new[] { "stand1", "walk", "run" })
            {
                var clip = rig.GetClip(motion, true);
                Assert.IsNotNull(clip, motion);
                Assert.True(clip.isLooping && !clip.legacy && clip.length > 0, motion);
                Assert.That(AssetDatabase.GetAssetPath(clip), Does.EndWith("/Models/npc_chowder.glb"));
            }
        }

        [TestCase(707, 3)]
        [TestCase(746, 3)]
        [TestCase(981, 1)]
        [TestCase(2882, 2)]
        [TestCase(2883, 2)]
        [TestCase(3076, 1)]
        [TestCase(3398, 3)]
        [TestCase(3629, 3)]
        public void NpcRigsKeepUnitScaleForTheirOutlinesInEveryIdle(int type, int idleCount)
        {
            var model = FFOne.World.WorldNpcCatalog.Load().Find(type).Model;
            var actor = Object.Instantiate(NativeModelAssets.Load(model));
            var pose = new Mesh();
            try
            {
                var rig = actor.GetComponentInChildren<NativeNpcAnimator>(true);
                var skins = actor.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                Assert.That(skins, Is.Not.Empty);
                foreach (var skin in skins)
                    Assert.That(skin.rootBone.localScale, Is.EqualTo(Vector3.one), skin.name);
                for (int i = 1; i <= idleCount; i++)
                {
                    string motion = "stand" + i;
                    var clip = rig.GetClip(motion, true);
                    Assert.IsNotNull(clip, motion);
                    clip.SampleAnimation(actor, clip.length * .5f);
                    foreach (var skin in skins)
                    {
                        // A unit conversion above the skeleton also scales the skinned
                        // normals used to extrude the outline.
                        Assert.Less(Vector3.Distance(skin.rootBone.lossyScale, Vector3.one), .0001f, motion);
                        skin.BakeMesh(pose);
                        Assert.That(pose.normals.Average(n => n.magnitude), Is.EqualTo(1).Within(.05f), motion);
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(pose);
                Object.DestroyImmediate(actor);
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
            string directory = "Assets/Characters/NPCs/" + name;
            Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"{directory}/Prefabs/{name}.prefab"));
            var controller = prefab.GetComponentInChildren<Animator>(true).runtimeAnimatorController as AnimatorOverrideController;
            Assert.That(AssetDatabase.GetAssetPath(controller), Is.EqualTo($"{directory}/Animation/{name}.overrideController"));
            Assert.That(AssetDatabase.GetAssetPath(controller["Motion.Rest"]), Is.EqualTo($"{directory}/Models/{name}.glb"));
        }

        [Test]
        public void BelladonnaVariantsShareMaterialsAndKeepTheirOwnMotions()
        {
            const string folder = "Assets/Characters/Fusions/fusion_belladonna";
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
                Assert.That(ContentPaths.Resolve("Assets/Resources/" + key + ".glb"), Is.EqualTo(source));
            }
        }

        [Test]
        public void CollectibleVariantsShareGeometryAndKeepTheirTexturesAndAnimations()
        {
            const string root = "Assets/Characters/Collectibles";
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
                Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(model), Is.Not.Null, key);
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

        [TestCase(EmbeddedAnimationCatalog.Catalog, typeof(EmbeddedAnimationCatalog))]
        [TestCase(NpcAnimationCues.Catalog, typeof(NpcAnimationCues))]
        public void AnimationCatalogsUseThePublishedAddress(string address, System.Type assetType)
        {
            string path = ContentPaths.ResourcePath(address);
            var entry = AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
            Assert.That(entry.address, Is.EqualTo(address));
            Assert.That(AssetDatabase.GetMainAssetTypeAtPath(path), Is.EqualTo(assetType));
        }

        [Test]
        public void EmbeddedAnimationAddressesSelectThePublishedSubAsset()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var entries = ContentPaths.Entries.Where(e => !string.IsNullOrEmpty(e.glbClip)).ToArray();
            var catalog = ContentAssets.Load<EmbeddedAnimationCatalog>(EmbeddedAnimationCatalog.Catalog);
            Assert.That(catalog, Is.Not.Null);
            Assert.That(catalog.Bindings.Select(b => (b.Address, b.ModelGuid, b.ClipName)),
                Is.EquivalentTo(entries.Select(e => (ContentPaths.Resource(e.old), e.guid, e.glbClip))));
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
            var published = ContentPaths.Entries.ToDictionary(entry => entry.old);
            using var sha = SHA256.Create();
            int retiredMeshes = 0, retiredTools = 0, retiredTerrainMeshes = 0;
            foreach(var move in plan["moves"])
            {
                string path=AssetDatabase.GUIDToAssetPath((string)move["guid"]),old=(string)move["old"],previous=(string)move["from"];
                // Native TerrainData owns the surface and grass in every cell.
                if ((string)move["reason"] == "terrain-Mesh")
                {
                    Assert.That(published.ContainsKey(old), Is.False, old);
                    Assert.That(File.Exists(path), Is.False, old);
                    retiredTerrainMeshes++;
                    continue;
                }
                // The historical plan predates the removal of exported mip chains.
                if (TextureOwnershipTests.IsArchivedLevel(old)) continue;
                // Scene-owned collision replaced a subset of the shared meshes and editor helpers.
                // Keep checking every surviving binding, including aliases and GLB sub-assets.
                if (!published.TryGetValue(old, out var entry))
                {
                    if (old.StartsWith("Assets/Resources/Environment/Shared/Meshes/collider__", System.StringComparison.Ordinal))
                    {
                        retiredMeshes++;
                        continue;
                    }
                    if ((string)move["reason"] == "collision-tool")
                    {
                        retiredTools++;
                        continue;
                    }
                }
                Assert.That(entry, Is.Not.Null, old);
                if (entry.glbLocalId != 0)
                {
                    // Several old addresses can now point to one embedded clip.
                    if (!entry.addressAlias) Assert.That(entry.previousGuid, Is.EqualTo((string)move["guid"]), old);
                    // Unity caches deleted GUID paths until the editor is restarted.
                    Assert.That(File.Exists(path), Is.False, path);
                    path = ContentPaths.CurrentPath(entry);
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(entry.guid));
                    Assert.That(AssetDatabase.LoadAllAssetsAtPath(path).Any(m =>
                        (string.IsNullOrEmpty(entry.glbClip) ? m is Mesh : m is AnimationClip && m.name == entry.glbClip) &&
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string guid, out long id) &&
                        guid == entry.guid && id == entry.glbLocalId), Is.True, old);
                    Assert.That(ContentPaths.Resolve(ContentPaths.Legacy(path)), Is.EqualTo(path));
                }
                else if (entry.addressAlias && old.EndsWith(".json", System.StringComparison.Ordinal))
                {
                    path = ContentPaths.CurrentPath(entry);
                    var document = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(path);
                    Assert.That(document, Is.Not.Null, old);
                    Assert.That(document.Identity, Is.EqualTo(old.Substring("Assets/Resources/".Length)));
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(entry.guid));
                    Assert.That(ContentPaths.ResourcePath(NativeData.Resource(document.Identity)), Is.EqualTo(path));
                }
                else if (entry.addressAlias && old.StartsWith("Assets/Generated/WorldModelTextures/", System.StringComparison.Ordinal))
                {
                    // The plan hashes a serialized Texture2D. Its editable PNG has its own identity.
                    Assert.That(entry.previousGuid, Is.EqualTo((string)move["guid"]), old);
                    Assert.That(File.Exists(path), Is.False, old);
                    path = ContentPaths.CurrentPath(entry);
                    var owner = published[ContentPaths.Legacy(path)];
                    Assert.That(owner.addressAlias, Is.False, old);
                    Assert.That(owner.guid, Is.EqualTo(entry.guid), old);
                    Assert.That(owner.sha256, Is.EqualTo(entry.sha256), old);
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(entry.guid), old);
                }
                else if (entry.addressAlias)
                {
                    path = ContentPaths.CurrentPath(entry);
                    Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(entry.guid), old);
                    using var stream = File.OpenRead(path);
                    string digest = System.BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    Assert.That(digest, Is.EqualTo((string)move["sha256"]), old);
                    Assert.That(ContentPaths.Resolve(ContentPaths.Legacy(path)), Is.EqualTo(path));
                }
                else
                {
                    Assert.That(AssetDatabase.AssetPathToGUID(path),Is.EqualTo((string)move["guid"]),old);
                    Assert.That(ContentPaths.Legacy(path),Is.EqualTo(old),path);
                }
                Assert.That(ContentPaths.Resolve((string)move["to"]),Is.EqualTo(path),"Subsequent move alias");
                Assert.That(ContentPaths.Resolve(old),Is.EqualTo(path),old);
                Assert.That(ContentPaths.Resolve(previous),Is.EqualTo(path),previous);
            }
            Assert.That(retiredMeshes, Is.EqualTo(82));
            Assert.That(retiredTools, Is.EqualTo(2));
            Assert.That(retiredTerrainMeshes, Is.EqualTo(4139));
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
            Assert.That(Directory.GetDirectories("Assets/Characters/Nanos").Length,Is.EqualTo(68));
            Assert.That(Directory.Exists("Assets/Characters/Nanos/Appearances"),Is.False);
        }
        [Test]
        public void NativeAssetsHaveNoMigrationSidecars()
        {
            var paths = AssetDatabase.GetAllAssetPaths().Where(path => path.StartsWith("Assets/"));
            Assert.That(paths.Where(path => path.Contains("/ImportMetadata/") || path.Contains("/Incoming/") ||
                path.EndsWith(".json") || path.EndsWith(".json.asset")), Is.Empty);
        }
        [Test]
        public void NoGenericSharedFoldersRemainInThePlayableContentLibrary()
        {
            var shared = new[] { "Assets/Characters", "Assets/Environment", "Assets/VFX", "Assets/UI", "Assets/Audio" }
                .SelectMany(folder => Directory.GetDirectories(folder, "*", SearchOption.AllDirectories))
                .Where(p=>string.Equals(Path.GetFileName(p),"shared",System.StringComparison.OrdinalIgnoreCase)).ToArray();
            // The converted artwork referenced by both UXML and USS has an explicit bundle owner.
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            foreach (string folder in shared)
            {
                Assert.That(folder.Replace('\\', '/'), Is.EqualTo("Assets/UI/Artwork/en/shared"));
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
