using System.IO;
using System.Linq;
using FFOne.Content;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class ContentLayoutTests
    {
        [TestCase("characters/player/shared/vehicle_animations")]
        [TestCase("characters/player/shared/locomotion_animations")]
        public void FormerSourceAddressAndNativeAddressShareOneDocument(string key)
        {
            var document = NativeData.Load(key);
            Assert.That(document, Is.Not.Null);
            Assert.That(ContentAssets.Load<NativeDataDocument>(key), Is.SameAs(document));
            string path = AssetDatabase.GetAssetPath(document);
            Assert.That(path, Is.EqualTo("Assets/Data/Tables/" + key + ".asset"));
            var entry = AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(path));
            Assert.That(entry.address, Is.EqualTo(NativeData.Resource(key)));
            Assert.That(entry.labels, Does.Contain(key));
            Assert.That(entry.parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog, Is.True);
        }

        [TestCase("Characters/Player/Equipment/Tops/shirt_ace", "f_shirt_ace")]
        [TestCase("Characters/Player/Equipment/Bottoms/pants_barberset", "m_pants_barberset")]
        [TestCase("Characters/Player/Vehicles/vehicle_benhoverboard", "vehicle_benhoverboard")]
        [TestCase("Environment/Buildings/Civic/FireStation_MTDB", "FireStation_MTDB_Part01")]
        public void PrefabUsesItsOwnModel(string folder, string name)
        {
            string prefab = $"Assets/{folder}/Prefabs/{name}.prefab";
            string model = $"Assets/{folder}/Models/{name}.glb";
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(prefab), Is.Not.Null);
            Assert.That(AssetDatabase.GetDependencies(prefab), Does.Contain(model));
        }

        const string PlayerRoot = "Assets/Characters/Player/";

        [Test]
        public void MaskVisibilityMatchesPublishedFacewearFamilies()
        {
            const string root = PlayerRoot + "Equipment/Facewear/";
            foreach (string model in Directory.EnumerateFiles(root, "*.glb", SearchOption.AllDirectories))
            {
                bool mask = model.Replace('\\', '/').StartsWith(root + "Masks/");
                Assert.That(NativeAvatarPreview.IsFaceMask(Path.GetFileNameWithoutExtension(model)), Is.EqualTo(mask), model);
            }
        }

        [TestCase(1, 1, 1, "Male")]
        [TestCase(2, 6, 25, "Female")]
        public void BasePartsFollowEquipmentChanges(int gender, int face, int hair, string body)
        {
            var root = new GameObject("Player wardrobe");
            try
            {
                var character = new Network.CharacterInfo();
                character.Style.Gender = gender;
                character.Style.FaceStyle = face;
                character.Style.HairStyle = hair;
                var preview = root.AddComponent<NativeAvatarPreview>();
                string[] VisibleModels()
                {
                    preview.Apply(character);
                    Assert.That(preview.LastError, Is.Null);
                    return root.GetComponentsInChildren<SkinnedMeshRenderer>().Select(r => r.sharedMesh)
                        .Concat(root.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh))
                        .Where(mesh => mesh).Select(mesh => AssetDatabase.GetAssetPath(mesh)).Distinct().ToArray();
                }

                string parts = PlayerRoot + "Base/" + body + "/";
                var initial = VisibleModels();
                foreach (string part in new[] { "UpperBody", "LowerBody", "Feet", "Hair", "Faces" })
                    Assert.That(initial.Any(path => path.StartsWith(parts + part + "/")), Is.True, part);
                Assert.That(initial.Any(path => path.Contains("/Equipment/")), Is.False);

                // A cap uses the alternate hair mesh and leaves the glasses visible.
                void Equip(int slot, int id) => character.Equipment[slot] = new Network.EquipmentItem { ItemType = slot, ItemId = id, Option = 1 };
                Equip(1, 1);
                Equip(2, 1);
                Equip(3, 1);
                Equip(4, 7);
                Equip(5, 110);
                var dressed = VisibleModels();
                Assert.That(dressed.Any(path => path.EndsWith("_naked.glb")), Is.False);
                foreach (string slot in new[] { "Tops", "Bottoms", "Shoes", "Headwear", "Facewear/Glasses" })
                    Assert.That(dressed.Any(path => path.StartsWith(PlayerRoot + "Equipment/" + slot + "/")), Is.True, slot);
                Assert.That(dressed.Any(path => path.StartsWith(parts + "Hair/") && path.EndsWith("_type02.glb")), Is.True);

                // Dark Avenger accepts ordinary glasses but must hide the Jetray mask.
                Equip(4, 108);
                Assert.That(VisibleModels().Any(path => path.Contains("/Facewear/Glasses/")), Is.True);
                Equip(5, 24);
                Assert.That(VisibleModels().Any(path => path.Contains("/Facewear/")), Is.False);
                Assert.That(character.Equipment[5].ItemId, Is.EqualTo(24));
                character.Equipment[4] = default;
                Assert.That(VisibleModels().Any(path => path.EndsWith("/glass_jetrayface.glb")), Is.True);

                Equip(4, 7);
                Equip(5, 110);
                character.Equipment[4].Option = 108 << 16;
                character.Equipment[5].Option = 24 << 16;
                Assert.That(VisibleModels().Any(path => path.Contains("/Facewear/")), Is.False);
                character.Equipment[4].Option = 1;
                Assert.That(VisibleModels().Any(path => path.EndsWith("/glass_jetrayface.glb")), Is.True);

                // A full helmet replaces the face and hides both hair and glasses.
                Equip(4, 84);
                Equip(5, 110);
                var helmet = VisibleModels();
                Assert.That(helmet.Any(path => path.StartsWith(parts + "Faces/") && path.EndsWith("_type02.glb")), Is.True);
                Assert.That(helmet.Any(path => path.Contains("/Hair/") || path.Contains("/Facewear/")), Is.False);
                System.Array.Clear(character.Equipment, 0, character.Equipment.Length);
                Assert.That(VisibleModels(), Is.EquivalentTo(initial));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [TestCase("shirt/m_shirt_naked", "m_shirt_naked", "Male/UpperBody")]
        [TestCase("shirt/f_shirt_naked", "f_shirt_naked", "Female/UpperBody")]
        [TestCase("pants/m_pants_naked", "m_pants_naked", "Male/LowerBody")]
        [TestCase("pants/f_pants_naked", "f_pants_naked", "Female/LowerBody")]
        [TestCase("collections/m_shoes_naked", "m_shoes_naked", "Male/Feet")]
        [TestCase("collections/f_pants_trandyset", "f_shoes_naked", "Female/Feet")]
        public void EmptyApparelSlotLoadsBasePart(string collection, string name, string folder)
        {
            string key = $"characters/player/items/{collection}/models/{name}/model.glb";
            AssertPlayerPart(key, PlayerRoot + "Base/" + folder, name);
        }

        [TestCase("Tops", "shirt_secretagent")]
        [TestCase("Bottoms", "pants_secretagent")]
        [TestCase("Shoes", "shoes_secretagent")]
        public void BankerAppearanceLoadsPlayerEquipment(string slot, string item)
        {
            string name = "f_" + item;
            AssertPlayerPart($"characters/player/hnpc/banker/{name}.glb", $"{PlayerRoot}Equipment/{slot}/{item}", name);
        }

        static void AssertPlayerPart(string key, string folder, string name)
        {
            string model = $"{folder}/Models/{name}.glb";
            Assert.That(ContentPaths.Resolve("Assets/Resources/" + key), Is.EqualTo(model));
            var prefab = NativeModelAssets.Load(key);
            Assert.That(prefab, Is.Not.Null, key);
            Assert.That(AssetDatabase.GetAssetPath(prefab), Is.EqualTo($"{folder}/Prefabs/{name}.prefab"));
            var renderers = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Assert.That(renderers, Is.Not.Empty, key);
            foreach (var renderer in renderers)
            {
                Assert.That(renderer.sharedMesh, Is.Not.Null, key);
                Assert.That(AssetDatabase.GetAssetPath(renderer.sharedMesh), Is.EqualTo(model), key);
                var materials = renderer.sharedMaterials;
                Assert.That(materials, Is.Not.Empty, key);
                foreach (var material in materials)
                {
                    Assert.That(material, Is.Not.Null, key);
                    Assert.That(AssetDatabase.GetAssetPath(material), Does.StartWith(folder + "/Materials/"), key);
                }
            }
        }

        [Test]
        public void HumanNpcCatalogUsesPlayerModelsAndTextures()
        {
            var catalog = NativeData.Load("data/hnpc/catalog");
            Assert.That(catalog, Is.Not.Null);
            var data = catalog.ToToken();
            var models = data["appearances"].SelectMany(appearance => appearance["parts"])
                .Select(part => (string)part["nativeAsset"]["path"]).Distinct().ToArray();
            var textures = data["textures"].Select(texture => (string)texture["path"]).Distinct().ToArray();
            Assert.That(models, Is.Not.Empty);
            Assert.That(textures, Is.Not.Empty);
            foreach (string key in models.Concat(textures))
            {
                string path = ContentPaths.Resolve("Assets/Resources/" + key);
                Assert.That(File.Exists(path), Is.True, key);
                // This hair texture also belongs to the Prince King Morbucks NPC.
                if (key == "characters/npcs/npc_hnpc17/npc_hnpc17.textures/m_head_002.png")
                    Assert.That(path, Does.StartWith("Assets/Characters/NPCs/").Or.StartWith(PlayerRoot), key);
                else
                    Assert.That(path, Does.StartWith(PlayerRoot), key);
            }
        }

        [Test]
        public void RecoveredContentHasStableAddressesOutsideResources()
        {
            Assert.False(File.Exists("Assets/Settings/Resources/FFOneContentIndex.json"));
            const string staging = "Assets/Incoming";
            if (Directory.Exists(staging))
                Assert.That(Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                    .Where(path => !path.EndsWith(".meta")), Is.Empty);
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var recoveredSounds = new[] { "run1_1", "run1_2", "skill0", "melee2_1", "melee2_2", "melee2_3" }
                .Select(cue => "Assets/Resources/audio/sfx/creatures/spawn_cs/" + cue + ".ogg").ToHashSet();
            var entries = ContentPaths.Entries.Where(e => e.path.Contains("/RecoveredScamper/") ||
                recoveredSounds.Contains(e.old) || e.old.Contains("/npc_numbuhtwo_face_talk")).ToArray();
            Assert.AreEqual(31, entries.Length); // Eight extracted PNG levels were retired.
            foreach (var entry in entries)
            {
                string path = ContentPaths.CurrentPath(entry);
                Assert.That(path, Does.Not.Contain("/Resources/"));
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(entry.guid));
                var address = settings.FindAssetEntry(entry.guid);
                if (path.Contains("/Editor/") || path.EndsWith(".glb")) Assert.IsNull(address, path);
                else
                {
                    Assert.IsNotNull(address, path);
                    Assert.AreEqual(ContentPaths.Resource(entry.old), address.address, path);
                    Assert.That(ContentAssets.Load<UnityEngine.Object>(address.address), Is.Not.Null, path);
                }
            }
            Assert.That(ContentAssets.Load<Shader>("Tutorial/DexterShipHologram"), Is.Not.Null);
        }

        [Test]
        public void AcceptedAssetLookupFollowsGuidAfterAnEditorMove()
        {
            string folder="Assets/__ContentLayoutMoveTest_"+System.Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets",Path.GetFileName(folder));
            try
            {
                string original=folder+"/Original.asset", moved=folder+"/Moved.asset";
                var catalog=ScriptableObject.CreateInstance<NativeContentCatalog>();
                AssetDatabase.CreateAsset(catalog,original);
                var entry=new ContentPaths.Entry { path=original, guid=AssetDatabase.AssetPathToGUID(original) };
                Assert.That(AssetDatabase.MoveAsset(original,moved),Is.Empty);
                Assert.That(ContentPaths.CurrentPath(entry),Is.EqualTo(moved));
                Assert.That(AssetDatabase.LoadAssetAtPath<NativeContentCatalog>(ContentPaths.CurrentPath(entry)),Is.SameAs(catalog));
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }
        [Test]
        public void StableAddressesResolvePublishedModelsDataAndFrontend()
        {
            Assert.That(ContentAssets.Load<NativeContentCatalog>("NativeContent"),Is.Not.Null);
            Assert.That(ContentAssets.Load<NativeModelCatalog>("NativeEditable/Index"),Is.Not.Null);
            Assert.That(ContentAssets.Load<VisualTreeAsset>("ui/views/Login"),Is.Not.Null);
            Assert.That(ContentAssets.Load<AudioClip>("audio/music/00_main_theme"),Is.Not.Null);
            Assert.That(NativeModelAssets.Load("characters/mobs/mob_almonster/mob_almonster"),Is.Not.Null);
            Assert.That(NativeData.Load("data/character_creation/appearance"),Is.Not.Null);
        }
        [Test]
        public void CatalogAddressesDoNotDependOnPhysicalResourcesFolders()
        {
            foreach(var old in new[]{"Assets/Resources/NativeContent.asset","Assets/Resources/NativeEditable/Index.asset","Assets/Scenes/Main.unity"})
            {
                var entry=ContentPaths.Entries.Single(e=>e.old==old);
                Assert.That(File.Exists(entry.path),Is.True,entry.path);
                Assert.That(AssetDatabase.AssetPathToGUID(entry.path),Is.EqualTo(entry.guid),entry.path);
                Assert.That(ContentPaths.Resolve(old),Is.EqualTo(entry.path));
                Assert.That(ContentPaths.Legacy(entry.path),Is.EqualTo(old));
            }
        }
        [Test]
        public void OriginalGlbTextureUrisRemainResolvableAfterLayoutChange()
        {
            const string original = "Assets/Resources/characters/mobs/mob_almonster/mob_almonster.glb";
            string model = ContentPaths.Resolve(original);
            var document = NativeGlbDocument.Read(model);
            foreach (var image in document.Json["images"])
            {
                string uri = (string)image["uri"];
                if (string.IsNullOrEmpty(uri) || uri.StartsWith("data:")) continue;
                string source = (string)image["extras"]?["ffoneSourceUri"] ?? uri;
                TextureOwnershipTests.AssertImageSource(original, model, source, uri);
            }
        }
    }
}
