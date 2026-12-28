using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.IO;
using System.Linq;
using System.Text;
using FFOne.Content;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class GlbPrefabAuthoringTests
    {
        string directory, source, variant;

        [SetUp]
        public void SetUp()
        {
            directory = "Assets/__GlbPrefab_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(directory));
            source = directory + "/Model.glb";
            variant = directory + "/Variant.prefab";
            WriteFixture(source);
            AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceSynchronousImport);
        }

        [TearDown]
        public void TearDown() => AssetDatabase.DeleteAsset(directory);

        GameObject SaveVariant()
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(source);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
            try
            {
                return PrefabUtility.SaveAsPrefabAsset(instance, variant);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        [Test]
        public void MovingSourceAndVariantPreservesGuidsAndLinks()
        {
            SaveVariant();
            string modelGuid = AssetDatabase.AssetPathToGUID(source);
            string prefabGuid = AssetDatabase.AssetPathToGUID(variant);
            Assert.That(AssetDatabase.MoveAsset(source, directory + "/Renamed.glb"), Is.Empty);
            Assert.That(AssetDatabase.MoveAsset(variant, directory + "/Renamed.prefab"), Is.Empty);
            Assert.That(AssetDatabase.GUIDToAssetPath(modelGuid), Is.EqualTo(directory + "/Renamed.glb"));
            Assert.That(AssetDatabase.GUIDToAssetPath(prefabGuid), Is.EqualTo(directory + "/Renamed.prefab"));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(prefabGuid));
            Assert.That(AssetDatabase.GetAssetPath(prefab.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh),
                Is.EqualTo(AssetDatabase.GUIDToAssetPath(modelGuid)));
            Assert.That(Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void VariantUsesGlbSubAssetsAndKeepsSkinAndAnimationBindings()
        {
            Assert.That(AssetImporter.GetAtPath(ContentPaths.Resolve(source)).GetType().FullName,
                Is.EqualTo("GLTFast.Editor.GltfImporter"));
            var assets = AssetDatabase.LoadAllAssetsAtPath(source);
            Assert.That(assets.OfType<Mesh>().Count(), Is.EqualTo(1));
            Assert.That(assets.OfType<Material>().Count(), Is.EqualTo(1));
            Assert.That(assets.OfType<AnimationClip>().Count(), Is.EqualTo(1));
            var prefab = SaveVariant();
            Assert.That(PrefabUtility.GetPrefabAssetType(prefab), Is.EqualTo(PrefabAssetType.Variant));
            var skin = prefab.GetComponentInChildren<SkinnedMeshRenderer>();
            Assert.That(ContentPaths.Legacy(AssetDatabase.GetAssetPath(skin.sharedMesh)), Is.EqualTo(source));
            Assert.That(ContentPaths.Legacy(AssetDatabase.GetAssetPath(skin.sharedMaterial)), Is.EqualTo(source));
            Assert.That(skin.bones.Single().IsChildOf(prefab.transform), Is.True);
            Assert.That(skin.sharedMesh.bindposes.Length, Is.EqualTo(1));
            Assert.That(skin.sharedMesh.boneWeights.Length, Is.EqualTo(3));
            var clip = prefab.GetComponent<Animation>().GetClip("stand1");
            Assert.That(clip, Is.Not.Null, "Legacy animation state names must survive publication: " +
                string.Join(",", AnimationUtility.GetAnimationClips(prefab).Select(c => c.name)));
            Assert.That(ContentPaths.Legacy(AssetDatabase.GetAssetPath(clip)), Is.EqualTo(source));
            Assert.That(AnimationUtility.GetCurveBindings(clip).Length, Is.EqualTo(3));
            Assert.That(AssetDatabase.GetDependencies(variant, true), Does.Contain(source));
        }

        [Test]
        public void SourceReimportPreservesMaterialMeshPrefabEditsAndGuids()
        {
            var prefab = SaveVariant();
            var skin = prefab.GetComponentInChildren<SkinnedMeshRenderer>();
            var mesh = Object.Instantiate(skin.sharedMesh);
            var material = Object.Instantiate(skin.sharedMaterial);
            var clip = Object.Instantiate(prefab.GetComponent<Animation>().GetClip("stand1"));
            AssetDatabase.CreateAsset(mesh, ContentPaths.Resolve(directory + "/edited.asset"));
            AssetDatabase.CreateAsset(material, ContentPaths.Resolve(directory + "/edited.mat"));
            AssetDatabase.CreateAsset(clip, ContentPaths.Resolve(directory + "/stand1.anim"));
            string meshPath = ContentPaths.Legacy(AssetDatabase.GetAssetPath(mesh)), materialPath = ContentPaths.Legacy(AssetDatabase.GetAssetPath(material));
            string meshGuid = AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(meshPath)), materialGuid = AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(materialPath));
            mesh.vertices = new[] { Vector3.zero, Vector3.right * 4, Vector3.up };
            material.renderQueue = 2451;
            clip.frameRate = 17;
            EditorUtility.SetDirty(mesh); EditorUtility.SetDirty(material); EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(mesh); AssetDatabase.SaveAssetIfDirty(material); AssetDatabase.SaveAssetIfDirty(clip);
            string prefabPath = ContentPaths.Legacy(AssetDatabase.GetAssetPath(prefab));
            var edit = PrefabUtility.LoadPrefabContents(ContentPaths.Resolve(prefabPath));
            try
            {
                var renderer = edit.GetComponentInChildren<SkinnedMeshRenderer>();
                renderer.sharedMesh = mesh;
                renderer.sharedMaterial = material;
                var player = edit.GetComponent<Animation>();
                player.RemoveClip("stand1");
                player.AddClip(clip, "stand1");
                player.clip = clip;
                new GameObject("Authored child").transform.SetParent(edit.transform, false);
                PrefabUtility.SaveAsPrefabAsset(edit, ContentPaths.Resolve(prefabPath));
            }
            finally { PrefabUtility.UnloadPrefabContents(edit); }
            string guid = AssetDatabase.AssetPathToGUID(variant);
            WriteFixture(source, 3);
            AssetDatabase.ImportAsset(source, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var again = AssetDatabase.LoadAssetAtPath<GameObject>(variant);
            Assert.That(again.transform.Find("Authored child"), Is.Not.Null);
            Assert.That(again.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh.vertices[1].x, Is.EqualTo(4));
            Assert.That(again.GetComponentInChildren<SkinnedMeshRenderer>().sharedMaterial.renderQueue, Is.EqualTo(2451));
            Assert.That(again.GetComponent<Animation>().GetClip("stand1").frameRate, Is.EqualTo(17));
            Assert.That(AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(meshPath)), Is.EqualTo(meshGuid));
            Assert.That(AssetDatabase.AssetPathToGUID(ContentPaths.Resolve(materialPath)), Is.EqualTo(materialGuid));
            Assert.That(AssetDatabase.AssetPathToGUID(variant), Is.EqualTo(guid));
            Assert.That(Mathf.Abs(AssetDatabase.LoadAssetAtPath<Mesh>(source).vertices[1].x), Is.EqualTo(3));
        }

        [Test]
        public void OccupiedDestinationLeavesBothAssetsIntact()
        {
            SaveVariant();
            string sourceGuid = AssetDatabase.AssetPathToGUID(source);
            string prefabGuid = AssetDatabase.AssetPathToGUID(variant);
            Assert.That(AssetDatabase.ValidateMoveAsset(variant, source), Is.Not.Empty);
            Assert.That(AssetDatabase.AssetPathToGUID(source), Is.EqualTo(sourceGuid));
            Assert.That(AssetDatabase.AssetPathToGUID(variant), Is.EqualTo(prefabGuid));
        }

        [Test]
        public void RealFusionButtercupPrefabMetadataDoesNotBecomeAContentDependency()
        {
            const string identity = "characters/fusions/fusion_buttercup/fusion_buttercup";
            var prefab = NativeModelAssets.Load(identity);
            string model = ContentPaths.Resolve("Assets/Resources/" + identity + ".glb");
            Assert.That(prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length, Is.GreaterThan(0));
            Assert.That(AssetDatabase.GetDependencies(AssetDatabase.GetAssetPath(prefab), true), Does.Contain(model));
            foreach (var component in prefab.GetComponentsInChildren<Component>(true))
            {
                using var serialized = new SerializedObject(component);
                var metadata = serialized.FindProperty("m_PrefabAsset");
                if (metadata != null && metadata.objectReferenceValue)
                    Assert.That(AssetDatabase.GetAssetPath(metadata.objectReferenceValue), Is.Not.EqualTo(model));
            }
        }

        internal static void WriteFixture(string path, float extent = 1)
        {
            using var binary = new MemoryStream();
            using var writer = new BinaryWriter(binary, Encoding.UTF8, true);
            var views = new JArray(); var accessors = new JArray();
            int Floats(string type, int count, params float[] values)
            {
                int offset = (int)binary.Position;
                foreach (float value in values) writer.Write(value);
                views.Add(new JObject { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = values.Length * 4 });
                accessors.Add(new JObject { ["bufferView"] = views.Count - 1, ["componentType"] = 5126, ["count"] = count, ["type"] = type });
                return accessors.Count - 1;
            }
            int position = Floats("VEC3", 3, 0, 0, 0, extent, 0, 0, 0, 1, 0);
            accessors[position]["min"] = new JArray(0, 0, 0);
            accessors[position]["max"] = new JArray(extent, 1, 0);
            int inverse = Floats("MAT4", 1, 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
            int weight = Floats("VEC4", 3, 1,0,0,0, 1,0,0,0, 1,0,0,0);
            int times = Floats("SCALAR", 2, 0, 1);
            accessors[times]["min"] = new JArray(0);
            accessors[times]["max"] = new JArray(1);
            int translation = Floats("VEC3", 2, 0,0,0, 0,1,0);
            int jointOffset = (int)binary.Position;
            for (int i = 0; i < 12; i++) writer.Write((ushort)0);
            views.Add(new JObject { ["buffer"] = 0, ["byteOffset"] = jointOffset, ["byteLength"] = 24 });
            accessors.Add(new JObject { ["bufferView"] = views.Count - 1, ["componentType"] = 5123, ["count"] = 3, ["type"] = "VEC4" });
            int joints = accessors.Count - 1;
            var json = new JObject {
                ["asset"] = new JObject { ["version"] = "2.0" },
                ["scene"] = 0,
                ["scenes"] = new JArray(new JObject { ["nodes"] = new JArray(0, 1) }),
                ["buffers"] = new JArray(new JObject { ["byteLength"] = binary.Length }), ["bufferViews"] = views, ["accessors"] = accessors,
                ["nodes"] = new JArray(new JObject { ["name"] = "Joint" }, new JObject { ["name"] = "Surface", ["mesh"] = 0, ["skin"] = 0 }),
                ["skins"] = new JArray(new JObject { ["inverseBindMatrices"] = inverse, ["joints"] = new JArray(0), ["skeleton"] = 0 }),
                ["materials"] = new JArray(new JObject { ["name"] = "Surface" }),
                ["meshes"] = new JArray(new JObject { ["name"] = "Triangle", ["primitives"] = new JArray(new JObject {
                    ["attributes"] = new JObject { ["POSITION"] = position, ["JOINTS_0"] = joints, ["WEIGHTS_0"] = weight }, ["material"] = 0 }) }),
                ["animations"] = new JArray(new JObject { ["name"] = "stand1",
                    ["samplers"] = new JArray(new JObject { ["input"] = times, ["output"] = translation }),
                    ["channels"] = new JArray(new JObject { ["sampler"] = 0, ["target"] = new JObject { ["node"] = 0, ["path"] = "translation" } }) })
            };
            byte[] text = Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
            int padded = (text.Length + 3) / 4 * 4;
            using var file = new BinaryWriter(File.Create(ContentPaths.FilePath(path)));
            file.Write(0x46546c67u); file.Write(2u); file.Write((uint)(12 + 8 + padded + 8 + binary.Length));
            file.Write((uint)padded); file.Write(0x4e4f534au); file.Write(text);
            for (int i = text.Length; i < padded; i++) file.Write((byte)' ');
            file.Write((uint)binary.Length); file.Write(0x004e4942u); file.Write(binary.ToArray());
        }
    }
}
