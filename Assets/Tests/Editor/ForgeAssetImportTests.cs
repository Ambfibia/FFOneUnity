using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class ForgeAssetImportTests
    {
        const string Mob = "Characters/Mobs/mob_epmetaltriangle";
        const string Nano = "Characters/Nanos/WayBig";
        string root;
        AddressableAssetSettings settings;

        [SetUp]
        public void SetUp()
        {
            // Stay outside the production postprocessor roots even during reimport.
            string folder = "__Forge" + Guid.NewGuid().ToString("N");
            root = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", folder));
            Assert.That(root, Is.EqualTo("Assets/" + folder));
            settings = AddressableAssetSettings.Create(root, "ForgeTestSettings", false, false);
        }

        [TearDown]
        public void TearDown()
        {
            if (settings)
            {
                foreach (var group in settings.groups.ToArray())
                {
                    if (!group || EditorUtility.IsPersistent(group)) continue;
                    foreach (var schema in group.Schemas.ToArray())
                        if (schema && !EditorUtility.IsPersistent(schema)) Object.DestroyImmediate(schema);
                    Object.DestroyImmediate(group);
                }
                Object.DestroyImmediate(settings);
            }
            if (AssetDatabase.IsValidFolder(root)) AssetDatabase.DeleteAsset(root);
        }

        [Test]
        public void PublishMobCreatesPlayablePrefabAndPreservesEdits()
        {
            const string source = "Assets/" + Mob + "/Source/Recovery/mob_epmetaltriangle";
            string model = ImportModel(Mob, source + ".glb", source + ".textures");
            string owner = root + "/" + Mob;
            string prefabPath = owner + "/Prefabs/mob_epmetaltriangle.prefab";
            string materialPath = owner + "/Materials/mob_epmetaltriangle.mat";
            string controllerPath = owner + "/Animation/mob_epmetaltriangle.overrideController";
            string texture = owner + "/Textures/mob_epmetaltriangle.png";
            string ramp = owner + "/Textures/ToonRamp9.png";

            ForgeAssetImport.Publish(new[] { model }, settings);
            AssertAddresses(model, prefabPath, materialPath, controllerPath, texture, ramp);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null);
            var renderer = prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
            Assert.That(AssetDatabase.GetAssetPath(renderer.sharedMesh), Is.EqualTo(model));
            var material = renderer.sharedMaterial;
            Assert.That(AssetDatabase.GetAssetPath(material), Is.EqualTo(materialPath));
            Assert.That(material.shader.name, Is.EqualTo("FFOne/NativeToon"));
            Assert.That(AssetDatabase.GetAssetPath(material.GetTexture("_MainTex")), Is.EqualTo(texture));
            Assert.That(AssetDatabase.GetAssetPath(material.GetTexture("_ShaderMap")), Is.EqualTo(ramp));
            AssertActorPlayback(prefab, model, controllerPath);

            var editable = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                editable.transform.localScale = Vector3.one * 2;
                PrefabUtility.SaveAsPrefabAsset(editable, prefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(editable); }
            material.SetFloat("_Outline", .009f);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            string prefabGuid = AssetDatabase.AssetPathToGUID(prefabPath);
            settings.FindAssetEntry(prefabGuid).SetAddress("custom/mob", false);
            var controllerData = File.ReadAllBytes(controllerPath);

            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            ForgeAssetImport.Publish(new[] { model }, settings);
            Assert.That(AssetDatabase.AssetPathToGUID(prefabPath), Is.EqualTo(prefabGuid));
            Assert.That(settings.FindAssetEntry(prefabGuid).address, Is.EqualTo("custom/mob"));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).transform.localScale, Is.EqualTo(Vector3.one * 2));
            Assert.That(AssetDatabase.LoadAssetAtPath<Material>(materialPath).GetFloat("_Outline"), Is.EqualTo(.009f));
            Assert.That(File.ReadAllBytes(controllerPath), Is.EqualTo(controllerData));
            AssertAddresses(model, materialPath, controllerPath, texture, ramp);
        }

        static void AssertActorPlayback(GameObject prefab, string model, string controllerPath)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var actor = instance.GetComponentInChildren<NativeNpcAnimator>(true);
                Assert.That(actor, Is.Not.Null);
                var animator = actor.Animator;
                animator.Rebind();
                animator.Update(0);
                var controller = animator.runtimeAnimatorController as AnimatorOverrideController;
                Assert.That(AssetDatabase.GetAssetPath(controller), Is.EqualTo(controllerPath));
                Assert.That(AssetDatabase.GetAssetPath(controller.runtimeAnimatorController), Is.EqualTo(NpcAnimatorPublication.GraphPath));
                var idle = actor.GetClip("stand1", true);
                Assert.That(AssetDatabase.GetAssetPath(idle), Is.EqualTo(model));
                Assert.That(controller["Motion.Rest"], Is.SameAs(idle));
                Assert.That(animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(idle));
                Assert.That(actor.PlayWorldIdle(0, false), Is.True);
                Assert.That(actor.Play("death", false), Is.True);
                animator.Update(.03f);
                animator.Update(.2f);
                animator.Update(0);
                Assert.That(animator.GetCurrentAnimatorClipInfo(0).Single().clip, Is.SameAs(actor.GetClip("death", false)));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void MarkedMediaUsesExistingKeysAndLeavesUnmarkedFilesAlone()
        {
            const string image = "Assets/" + Mob + "/Source/Recovery/mob_epmetaltriangle.textures/ToonRamp9.png";
            string path = root + "/published.png";
            string other = root + "/unrelated.png";
            File.Copy(image, path);
            File.WriteAllText(path + ".meta", "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") +
                "\nlabels:\n- FusionForge\nTextureImporter:\n  externalObjects: {}\n  serializedVersion: 13\n  nPOTScale: 0\n");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            ImportCopy(image, other);

            ForgeAssetImport.Publish(new[] { path, other, path }, settings);
            AssertAddresses(path);
            Assert.That(settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(other)), Is.Null);
            Assert.That(ContentLayoutSetup.ArtworkAddress("Assets/UI/Icons/Nanos/1.png"), Is.EqualTo("icons/Nanos/1"));
            Assert.That(ContentLayoutSetup.ArtworkAddress("Assets/UI/Artwork/en/gameplay/minimap/new-mail.png"),
                Is.EqualTo("ui/en/gameplay/minimap/new-mail"));
        }

        [Test]
        public void ConflictingAddressRollsBackNewPrefabAndMaterials()
        {
            const string source = "Assets/" + Mob + "/Source/Recovery/mob_epmetaltriangle";
            string model = ImportModel(Mob, source + ".glb", source + ".textures");
            string owner = root + "/" + Mob;
            string ramp = owner + "/Textures/ToonRamp9.png";
            ForgeAddressables.Register(new[] { ramp }, settings);
            string reserved = "ffone/" + AssetDatabase.AssetPathToGUID(model);
            var entry = settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(ramp));
            entry.SetAddress(reserved, false);

            var error = Assert.Throws<InvalidDataException>(() => ForgeAssetImport.Publish(new[] { model }, settings));
            Assert.That(error.Message, Does.Contain(reserved));
            Assert.That(entry.address, Is.EqualTo(reserved));
            Assert.That(File.Exists(model), Is.True);
            foreach (string folder in new[] { "Animation", "Materials", "Prefabs" })
                Assert.That(AssetDatabase.IsValidFolder(owner + "/" + folder), Is.False);
        }

        [Test]
        public void PublishNanoKeepsLegacyClipsAndRegistersController()
        {
            const string source = "Assets/" + Nano;
            string model = ImportModel(Nano, source + "/Models/nano_waybig.glb", source + "/Textures");
            string owner = root + "/" + Nano;
            string prefabPath = owner + "/Prefabs/WayBig.prefab";
            string controllerPath = owner + "/Animation/nano_waybig.controller";

            ForgeAssetImport.Publish(new[] { model }, settings);
            AssertAddresses(model, prefabPath, controllerPath);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            var legacy = prefab.GetComponentInChildren<Animation>(true);
            Assert.That(legacy, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(legacy.GetClip("call")), Is.EqualTo(model));
            var controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(controllerPath);
            Assert.That(controller.animationClips.Select(clip => clip.name), Is.EquivalentTo(new[] { "stand1", "call" }));
            Assert.That(controller.animationClips.All(clip => !clip.legacy), Is.True);
        }

        string ImportModel(string relativeOwner, string source, string textures)
        {
            string owner = root;
            foreach (string part in relativeOwner.Split('/'))
            {
                AssetDatabase.CreateFolder(owner, part);
                owner += "/" + part;
            }
            AssetDatabase.CreateFolder(owner, "Models");
            AssetDatabase.CreateFolder(owner, "Textures");
            foreach (string png in Directory.GetFiles(textures, "*.png"))
                ImportCopy(png, owner + "/Textures/" + Path.GetFileName(png));
            string model = owner + "/Models/" + Path.GetFileName(source);
            ImportCopy(source, model);
            var importer = AssetImporter.GetAtPath(model);
            importer.userData = AssetImporter.GetAtPath(source).userData;
            importer.SaveAndReimport();
            return model;
        }

        static void ImportCopy(string source, string path)
        {
            File.Copy(source, path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        void AssertAddresses(params string[] paths)
        {
            foreach (string path in paths)
            {
                string guid = AssetDatabase.AssetPathToGUID(path);
                var entry = settings.FindAssetEntry(guid);
                Assert.That(entry, Is.Not.Null, path);
                Assert.That(entry.address, Is.EqualTo("ffone/" + guid), path);
            }
        }
    }
}
