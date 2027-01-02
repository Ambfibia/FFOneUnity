using System;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class PlacementDataTests
    {
        PlacementData data;
        JObject actors, mobs, xdt, paths;

        [SetUp]
        public void SetUp()
        {
            xdt = JObject.Parse(@"{
                'm_pInstanceTable': {
                    'm_pInstanceData': [
                        {'m_iInstanceNameID': 1, 'm_iZoneX': 1, 'm_iZoneY': 2},
                        {'m_iInstanceNameID': 2, 'm_iZoneX': 1, 'm_iZoneY': 2}
                    ],
                    'm_pWarpNameData': [{}, {'m_pstrNameString': 'East'}, {'m_pstrNameString': 'West'}],
                    'm_pWarpData': [{'m_iToMapNum': 1, 'm_iNpcNumber': 20, 'm_iLimit_TaskID': 125}]
                },
                'm_pNpcTable': {
                    'm_pNpcData': [
                        {'m_iNpcNumber': 20, 'm_iNpcName': 1, 'm_iTeam': 1, 'm_iHNpc': 1},
                        {'m_iNpcNumber': 57, 'm_iNpcName': 2, 'm_iTeam': 2}
                    ],
                    'm_pNpcStringData': [{}, {'m_strName': 'Guide'}, {'m_strName': 'Enemy'}]
                },
                'm_pMissionTable': {'m_pMissionData': [{
                    'm_iHTaskID': 125, 'm_iHMissionID': 50, 'm_iRequireInstanceID': 0, 'm_iHTaskType': 2,
                    'm_iHNPCID': 0, 'm_iHTerminatorNPCID': 57, 'm_iCSUDEFNPCID': 0, 'm_iCSUEnemyID': [0,0,0],
                    'm_iSUOutgoingTask': 128
                }, {
                    'm_iHTaskID': 128, 'm_iHMissionID': 50, 'm_iRequireInstanceID': 1,
                    'm_iHNPCID': 20, 'm_iHTerminatorNPCID': 0, 'm_iCSUDEFNPCID': 0, 'm_iCSUEnemyID': [57,0,0],
                    '_ffoneMissionStage': {'before': [{'npc_id': 9}], 'visibility': [{'npc_ids': [11]}]}
                }]}
            }");
            actors = JObject.Parse(@"{
                'NPCs': {
                    '6': {'iNPCType': 20, 'iX': 64000.5, 'iY': 110000, 'iZ': -123.97, 'iAngle': -45, 'bHidden': true},
                    '8': {'iNPCType': 20, 'iX': 64000, 'iY': 110000, 'iZ': 100, 'iAngle': 180, 'iMapNum': 1},
                    '10': {'iNPCType': 20, 'iX': 64000, 'iY': 110000, 'iZ': 100, 'iAngle': 180, 'iMapNum': 2}
                }
            }");
            mobs = JObject.Parse("{'mobs': {}, 'groups': {}}");
            paths = JObject.Parse("{'npc': {'a': {'aNPCIDs': [7]}}}");
            var tiles = new[] { WorldTileReference.At(1, 2) };
            data = new PlacementData(tiles, xdt, actors, mobs, paths);
        }

        [Test]
        public void SharedSceneKeepsWorldAndInstanceIdentitiesSeparate()
        {
            Assert.AreSame(actors["NPCs"]["6"], data.Rows(data.World.Single()).Single());
            Assert.AreSame(actors["NPCs"]["8"], data.Rows(data.Instances[0]).Single());
            Assert.AreSame(actors["NPCs"]["10"], data.Rows(data.Instances[1]).Single());
            CollectionAssert.AreEquivalent(new[] { 125, 128 }, data.Tasks(1, 57).Select(t => t.Key));
            Assert.IsEmpty(data.Tasks(2, 57));
            Assert.IsEmpty(data.Tasks(2));
            Assert.AreEqual(125, data.Tasks(0, 20).Single().Key);
            Assert.That(data.Names[20], Does.Contain("HNPC"));
        }

        [Test]
        public void MovePreservesKeyAndUntouchedFractionalAxes()
        {
            var row = data.Rows(data.World.Single()).Single();
            var position = PlacementData.Position(row);
            Assert.AreEqual(-1.23f, position.y, .00001f);
            Assert.AreEqual(135, PlacementData.Heading(row));
            position.z = 1153;
            Assert.IsTrue(data.Move(data.World.Single(), row, position));
            Assert.AreEqual("6", PlacementData.Key(row));
            Assert.AreEqual(64000.5, (double)row["iX"]);
            Assert.AreEqual(115300, (int)row["iY"]);
            Assert.AreEqual(-123.97, (double)row["iZ"]);
            Assert.IsTrue((bool)row["bHidden"]);
            var saved = row.DeepClone();
            Assert.IsFalse(data.Move(data.World.Single(), row, Vector3.zero));
            Assert.IsTrue(JToken.DeepEquals(saved, row));
        }

        [Test]
        public void AddAndRemovePreserveOriginalRowsAndRouteHostilesToMobs()
        {
            var saved = actors.DeepClone();
            var location = data.Instances[1];
            var point = new Vector3(800, 42, 1050);
            var actor = data.Add(location, 20, point);
            Assert.AreSame(actor, actors["NPCs"]["11"]);
            Assert.AreEqual(2, (int)actor["iMapNum"]);
            Assert.AreEqual(point, PlacementData.Position(actor));
            data.Remove(actor);
            Assert.IsTrue(JToken.DeepEquals(saved, actors));
            var mob = data.Add(data.World.Single(), 57, point);
            Assert.AreSame(mob, mobs["mobs"]["0"]);
            Assert.IsNull(mob["iMapNum"]);
            Assert.IsNull(data.Add(location, 20, new Vector3(1024, 0, 1050)));
            Assert.Throws<System.IO.InvalidDataException>(() => data.Add(location, 999, point));
        }

        [Test]
        public void RemovingHighestPlacementKeepsItsKeyReservedAfterReopening()
        {
            var point = new Vector3(800, 42, 1050);
            var npc = data.Add(data.World.Single(), 20, point);
            var mob = data.Add(data.World.Single(), 57, point);
            data.Remove(npc);
            data.Remove(mob);
            data.PreservePlacementKeys();

            var reopened = new PlacementData(new[] { WorldTileReference.At(1, 2) }, xdt,
                actors.DeepClone(), mobs.DeepClone(), paths);
            var location = reopened.World.Single();
            Assert.AreEqual("6", PlacementData.Key(reopened.Rows(location).Single()));
            Assert.AreEqual("12", PlacementData.Key(reopened.Add(location, 20, point)));
            Assert.AreEqual("1", PlacementData.Key(reopened.Add(location, 57, point)));
        }

        [TestCase("6")]
        [TestCase("8")]
        [TestCase("10")]
        public void LinkedPlacementCannotBeDeleted(string key)
        {
            var row = (JObject)actors["NPCs"][key];
            Assert.Throws<InvalidOperationException>(() => data.Remove(row));
            Assert.AreSame(row, actors["NPCs"][key]);
        }

        [Test]
        public void SceneControlsBindToTypedTemplateElements()
        {
            const string folder = "Assets/Editor/Authoring/";
            var toolbar = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(folder + "PlacementToolbar.uxml").CloneTree();
            Assert.IsTrue(toolbar.Q<Toggle>().value);
            Assert.NotNull(toolbar.Q<Button>(className: "placement-arm"));
            var body = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(folder + "PlacementDetails.uxml").CloneTree();
            Assert.NotNull(body.Q<Vector3Field>());
            Assert.IsTrue(body.Q<FloatField>(className: "placement-angle").isDelayed);
            Assert.AreEqual(Enum.GetValues(typeof(PlacementLibrary.Tab)).Length,
                toolbar.Query<Button>(className: "placement-tab").ToList().Count);
            Assert.NotNull(toolbar.Q<DropdownField>(className: "placement-category"));
            var preview = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(folder + "PlacementObject.uxml").CloneTree();
            Assert.NotNull(preview.Q<Image>());
            Assert.NotNull(preview.Q<DropdownField>(className: "placement-variants"));
            var entry = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(folder + "PlacementRow.uxml").CloneTree();
            Assert.NotNull(entry.Q<Image>(className: "placement-thumb"));
            Assert.NotNull(entry.Q<Label>(className: "placement-name"));
            Assert.NotNull(entry.Q<Label>(className: "placement-subtitle"));
            Assert.IsFalse(body.Q<Foldout>().value);
        }

        [Test]
        public void DockedCatalogSwitchesBetweenDragRowsAndNpcToolsWithoutEdits()
        {
            if (!System.IO.File.Exists(System.IO.Path.Combine(FFOne.Editor.Integration.DevelopmentSettings.ServerDirectory, "tabledata", "xdt.json")))
                Assert.Ignore("The authoring workspace requires RustyFusion/tabledata.");
            var window = ScriptableObject.CreateInstance<PlacementWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(50, 50, 380, 780);
                var root = window.rootVisualElement;
                var list = root.Q<ListView>(className: "author-list");
                var tabs = root.Query<Button>(className: "placement-tab").ToList();
                var npc = root.Q(className: "placement-npc-tools");
                Assert.NotNull(npc, root.Q<Label>(className: "author-status").text);
                Assert.IsTrue(npc.ClassListContains("placement-hidden"));
                Assert.AreEqual(62, list.fixedItemHeight);
                var search = root.Q<TextField>(className: "author-search");
                search.value = "нет такой записи";
                Assert.IsEmpty(list.itemsSource);
                void Press(PlacementLibrary.Tab section)
                {
                    var button = tabs[(int)section];
                    using var evt = NavigationSubmitEvent.GetPooled();
                    evt.target = button;
                    button.SendEvent(evt);
                }
                Press(PlacementLibrary.Tab.Npcs);
                Assert.IsFalse(npc.ClassListContains("placement-hidden"));
                Assert.AreEqual(26, list.fixedItemHeight);
                Assert.AreEqual("", search.value);
                Press(PlacementLibrary.Tab.Nature);
                Assert.IsTrue(npc.ClassListContains("placement-hidden"));
                Assert.Greater(list.itemsSource.Count, 0);
                Assert.AreEqual(62, list.fixedItemHeight);
                Assert.NotNull(root.Q<Image>(className: "placement-preview"));
                Assert.IsTrue(root.Q<Button>(className: "author-save").ClassListContains("author-hidden"));
                Assert.IsFalse(window.hasUnsavedChanges);
            }
            finally { window.Close(); }
        }

        [Test]
        public void LibraryTabsCoverEveryPublishedEntryIncludingPartsAndAssemblies()
        {
            var source = EnvironmentLibraryBuilder.Load();
            var catalog = new PlacementLibrary(source);
            var all = catalog.Browse(PlacementLibrary.Tab.All).ToArray();
            var sections = Enum.GetValues(typeof(PlacementLibrary.Tab)).Cast<PlacementLibrary.Tab>()
                .Where(tab => tab != PlacementLibrary.Tab.All && tab != PlacementLibrary.Tab.Npcs)
                .SelectMany(tab => catalog.Browse(tab)).ToArray();
            Assert.AreEqual(all.Length, sections.Length);
            Assert.IsTrue(all.ToHashSet().SetEquals(sections));
            var entries = all.SelectMany(c => c.Variants).ToArray();
            Assert.AreEqual(source.CompoundEntries.Length + source.Entries.Length, entries.Length);
            Assert.IsTrue(entries.ToHashSet().SetEquals(source.CompoundEntries.Concat(source.Entries)));
            Assert.IsEmpty(catalog.Browse(PlacementLibrary.Tab.Npcs));
            Assert.IsTrue(all.All(card => catalog[card.Row] == card));
            Assert.IsTrue(all.Select(c => c.Category).Distinct().All(key => PlacementLibrary.Title(key) != key));
        }

        const string CompleteTrees = "Assets/Environment/Vegetation/Trees/Complete/";

        [Test]
        public void CompleteTreesCanBePlacedFromTheProject()
        {
            var library = new PlacementLibrary(EnvironmentLibraryBuilder.Load());
            string[] trees = AssetDatabase.FindAssets("t:Prefab", new[] { CompleteTrees + "Prefabs" });
            Assert.IsNotEmpty(trees);
            foreach (string guid in trees)
            {
                var entry = library.FindPrefab(guid);
                Assert.IsNotNull(entry, AssetDatabase.GUIDToAssetPath(guid));
                Assert.AreEqual("Vegetation/Trees", entry.Category);
                Assert.AreEqual(guid, PlacementLibrary.PrefabGuid(entry));
            }
        }

        [Test]
        public void TreePrefabsCarryTheirCollisionWhenPlacedDirectly()
        {
            var trees = AssetDatabase.FindAssets("t:Prefab", new[] { CompleteTrees + "Prefabs" });
            Assert.AreEqual(260, trees.Length);
            var position = new Vector3(7, 3, -19);
            var tilt = Quaternion.Euler(12, 31, -8);
            using var cell = new GroundingTestCell();
            var placed = new System.Collections.Generic.List<GameObject>(trees.Length);
            foreach (string guid in trees)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var tree = cell.PlacePrefab(prefab);
                placed.Add(tree);
                var trunk = tree.GetComponent<MeshCollider>();
                Assert.IsTrue(trunk && trunk.enabled && tree.activeInHierarchy, path);
                Assert.AreSame(prefab.GetComponent<MeshCollider>(), PrefabUtility.GetCorrespondingObjectFromSource(trunk), path);
                WorldSourceBindingsTests.AssertTree(trunk, path);
                foreach (var renderer in tree.GetComponentsInChildren<MeshRenderer>(true))
                {
                    Assert.IsTrue(renderer.enabled && renderer.gameObject.activeInHierarchy, path);
                    foreach (var material in renderer.sharedMaterials)
                    {
                        var materialPath = AssetDatabase.GetAssetPath(material);
                        Assert.AreEqual(System.IO.Path.GetFileNameWithoutExtension(materialPath), material.name, materialPath);
                    }
                    var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                    Assert.GreaterOrEqual(mesh.vertexCount, 3, path);
                    for (int i = 0; i < mesh.subMeshCount; i++)
                    {
                        Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(i), path);
                        Assert.GreaterOrEqual(mesh.GetIndexCount(i), 3u, path);
                    }
                }
                tree.transform.SetPositionAndRotation(position, tilt);
                tree.transform.localScale = Vector3.one * 1.25f;
            }

            Physics.SyncTransforms();
            foreach (var tree in placed)
            {
                var collider = tree.GetComponent<MeshCollider>();
                var ray = ThroughLargestFace(tree.GetComponent<MeshFilter>(), out var point);
                Assert.IsTrue(collider.Raycast(ray, out var hit, ProbeLength), tree.name);
                Assert.Less(Vector3.Distance(point, hit.point), .001f, tree.name);
            }

            var tree02 = placed.Single(t => t.name == "Tree_02");
            var foliage = tree02.transform.GetChild(0).GetComponent<MeshFilter>();
            var leafRay = ThroughLargestFace(foliage, out _);
            Assert.IsFalse(tree02.GetComponent<MeshCollider>().Raycast(leafRay, out _, ProbeLength), foliage.name);
        }

        const float ProbeLength = .02f;

        // Cross the middle of a real rendered triangle, even after moving or tilting the prefab.
        static Ray ThroughLargestFace(MeshFilter filter, out Vector3 point)
        {
            var vertices = filter.sharedMesh.vertices;
            var indices = filter.sharedMesh.triangles;
            Vector3 center = default, normal = default;
            for (int i = 0; i < indices.Length; i += 3)
            {
                var a = vertices[indices[i]];
                var b = vertices[indices[i + 1]];
                var c = vertices[indices[i + 2]];
                var cross = Vector3.Cross(b - a, c - a);
                if (cross.sqrMagnitude <= normal.sqrMagnitude) continue;
                normal = cross;
                center = (a + b + c) / 3;
            }
            Assert.Greater(normal.sqrMagnitude, 0f, filter.name);
            point = filter.transform.TransformPoint(center);
            var outward = filter.transform.TransformDirection(normal.normalized);
            return new Ray(point + outward * (ProbeLength / 2), -outward);
        }

        [Test]
        public void LibrarySearchIncludesVariantNamesAndPrefersAuthoredAssemblies()
        {
            var source = ScriptableObject.CreateInstance<EnvironmentLibrary>();
            try
            {
                var blue = new EnvironmentLibrary.Entry { Name = "Bridge", CardKey = "bridge",
                    Category = "Infrastructure/Bridges", PrefabGuid = "blue" };
                var red = new EnvironmentLibrary.Entry { Name = "Red bridge", CardKey = "bridge",
                    Category = "Infrastructure/Bridges", PrefabGuid = "red", AssemblyGuid = "assembly" };
                var rail = new EnvironmentLibrary.Entry { Name = "Rail", CardKey = "bridge",
                    Category = "Infrastructure/Fences", PrefabGuid = "rail" };
                source.Entries = new[] { blue, red, rail };
                var catalog = new PlacementLibrary(source);
                var bridge = catalog.Browse(PlacementLibrary.Tab.City, "Infrastructure/Bridges").Single();
                CollectionAssert.AreEqual(new[] { blue, red }, bridge.Variants);
                StringAssert.Contains("Red bridge", bridge.Row.Search);
                StringAssert.Contains("Мосты", bridge.Row.Search);
                Assert.AreEqual("blue", PlacementLibrary.PrefabGuid(blue));
                Assert.AreEqual("assembly", PlacementLibrary.PrefabGuid(red));
                Assert.AreSame(red, catalog.FindPrefab("assembly"));
                Assert.AreSame(blue, catalog.FindPrefab("blue"));
                Assert.IsNull(catalog.FindPrefab("unrelated"));
                Assert.AreEqual(2, catalog.Browse(PlacementLibrary.Tab.City).Count());
            }
            finally { UnityEngine.Object.DestroyImmediate(source); }
        }
    }
}
