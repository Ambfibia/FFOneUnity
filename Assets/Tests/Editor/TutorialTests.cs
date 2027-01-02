using FFOne.Content;
using System;
using System.Linq;
using FFOne.Editor;
using FFOne.Tutorial;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Timeline;

namespace FFOne.Tests
{
    public sealed class TutorialTests
    {
        [Test]
        public void TutorialActorDefinitionsMatchAcceptedNpcAttributes()
        {
            var content = FFOne.Content.ContentAssets.Load<TutorialContent>("Tutorial/Content");
            Assert.That(content, Is.Not.Null);
            var xdt = FFOne.Content.NativeData.Object("data/tables/xdt");
            var rows = xdt["m_pNpcTable"]["m_pNpcData"].ToDictionary(row => (int)row["m_iNpcNumber"]);
            Assert.That(content.Actors, Is.Not.Empty);
            foreach (var actor in content.Actors)
            {
                Assert.That(rows.ContainsKey(actor.NpcType), Is.True, "NPC " + actor.NpcType);
                var row = rows[actor.NpcType];
                Assert.That(actor.MaxHp, Is.EqualTo((int)row["m_iHP"]), "HP " + actor.NpcType);
                Assert.That(actor.Style, Is.EqualTo((int)row["m_iNpcStyle"]), "Style " + actor.NpcType);
                Assert.That(actor.Class, Is.EqualTo((int)row["m_iNpcType"]), "Class " + actor.NpcType);
                Assert.That(actor.Scale, Is.EqualTo((float)row["m_fScale"]), "Scale " + actor.NpcType);
                Assert.That(actor.AttackRange, Is.EqualTo((int)row["m_iAtkRange"] / 100f), "Attack range " + actor.NpcType);
                Assert.That(actor.Height, Is.EqualTo((int)row["m_iHeight"] / 100f), "Height " + actor.NpcType);
                Assert.That(actor.Radius, Is.EqualTo((int)row["m_iRadius"] / 100f), "Radius " + actor.NpcType);
            }
        }

        [Test]
        public void ActorAttributeRefreshPreservesAuthoredIdentityAndRejectsIncompleteTablesBeforeMutation()
        {
            var content = ScriptableObject.CreateInstance<TutorialContent>();
            var model = new GameObject("Accepted model");
            try
            {
                var actor = new TutorialActorDefinition { NpcType = 2674, MaxHp = 361, Name = "Authored name", Model = model };
                var actors = new[] { actor }; content.Actors = actors; content.ButtercupNano = model;
                var cinematics = content.Cinematics; var audio = content.Audio;
                var xdt = JObject.Parse("{\"m_pNpcTable\":{\"m_pNpcData\":[{\"m_iNpcNumber\":2674,\"m_iHP\":400,\"m_iNpcStyle\":2,\"m_iNpcType\":0,\"m_fScale\":1.5,\"m_iAtkRange\":1740,\"m_iHeight\":180,\"m_iRadius\":60}]}}");
                Assert.That(TutorialActorAttributes.RefreshActorDefinitions(content, xdt), Is.EqualTo(1));
                Assert.That(actor.MaxHp, Is.EqualTo(400)); Assert.That(actor.Height, Is.EqualTo(1.8f));
                Assert.That(actor.Name, Is.EqualTo("Authored name")); Assert.That(actor.Model, Is.SameAs(model));
                Assert.That(content.Actors, Is.SameAs(actors)); Assert.That(content.ButtercupNano, Is.SameAs(model));
                Assert.That(content.Cinematics, Is.SameAs(cinematics)); Assert.That(content.Audio, Is.SameAs(audio));
                Assert.That(TutorialActorAttributes.RefreshActorDefinitions(content, xdt), Is.Zero, "Repair must be idempotent.");
                actor.MaxHp = 123;
                content.Actors = new[] { actor, new TutorialActorDefinition { NpcType = 999999 } };
                Assert.Throws<InvalidOperationException>(() => TutorialActorAttributes.RefreshActorDefinitions(content, xdt));
                Assert.That(actor.MaxHp, Is.EqualTo(123), "A missing later NPC row must not partially update earlier definitions.");
            }
            finally { UnityEngine.Object.DestroyImmediate(content); UnityEngine.Object.DestroyImmediate(model); }
        }

        [Test]
        public void OriginalNpcGravitySettlesAtFloorAndCapsFallSpeed()
        {
            Assert.That(TutorialController.AdvanceGrounding(11, 12, -3, .1f), Is.EqualTo((12f, 0f)));
            Assert.That(TutorialController.AdvanceGrounding(17, 11, 0, .1f), Is.EqualTo((16.9f, -1f)));
            Assert.That(TutorialController.AdvanceGrounding(12, 11, -9, .2f), Is.EqualTo((11f, 0f)));
            Assert.That(TutorialController.AdvanceGrounding(100, null, -9, 1), Is.EqualTo((90f, -10f)));
        }
        [Test]
        public void TutorialDamagePreservesStyleAdvantageAndInvulnerability()
        {
            Assert.That(TutorialController.VirtualDamage(-1, 1, false), Is.EqualTo(100), "No active Nano weak damage");
            Assert.That(TutorialController.VirtualDamage(1, 0, false), Is.EqualTo(300), "Buttercup style advantage");
            Assert.That(TutorialController.VirtualDamage(1, 1, false), Is.EqualTo(200));
            Assert.That(TutorialController.VirtualDamage(1, 2, false), Is.EqualTo(100));
            Assert.That(TutorialController.VirtualDamage(1, 0, true), Is.Zero, "The stun lesson's original-English target cannot die");
            Assert.That(TutorialController.VirtualDamage(4, 0, false), Is.Zero);
        }
        [Test]
        public void StaticTutorialMaterialBindsOriginalTextureAndEncodedPalette()
        {
            var tree = NativeModelAssets.Load("objects/nature/dt_tree_05/models/dt_tree_09_01_default/visual.glb");
            Assert.That(tree, Is.Not.Null);
            var material = tree.GetComponentsInChildren<MeshRenderer>(true).Single().sharedMaterial;
            Assert.That(material.shader.name, Is.EqualTo("FFOne/NativeWorld"));
            Assert.That(material.GetTexture("_MainTex"), Is.Not.Null, "Static extras have a different schema from animated extras.ffone.");
            Assert.That(material.GetVector("_Color").x, Is.EqualTo(.23529413f).Within(.00001));
            Assert.That(material.GetVector("_Emission").x, Is.EqualTo(.29411766f).Within(.00001));
            Assert.That(material.GetFloat("_SrcBlend"), Is.EqualTo((float)UnityEngine.Rendering.BlendMode.SrcAlpha));
        }
        [Test]
        public void LegacyStagesRetainSparseStepsAndInputLocks()
        {
            Assert.That(TutorialStages.All.Length, Is.EqualTo(74));
            Assert.That(TutorialStages.All.Select(s => (s.Chapter, s.Step)).Distinct().Count(), Is.EqualTo(74));
            Assert.That(TutorialStages.Get(3, 100).Name, Is.EqualTo("NumbuhTwoDelay"));
            Assert.That(TutorialStages.Get(4, 210).Scene, Is.EqualTo(TutorialScene.InfectionB));
            Assert.That(TutorialStages.Get(0, 3).Allows(17), Is.True, "Look stage permits mouse");
            Assert.That(TutorialStages.Get(0, 3).Allows(0), Is.False, "Look stage locks forward movement");
            Assert.That(TutorialStages.Get(0, 7).Allows(0), Is.True);
            Assert.That(TutorialStages.Get(0, 7).Allows(1), Is.False, "Forward stage locks backward movement");
            Assert.That(TutorialStages.Get(5, 4).AllowedInputs, Is.EqualTo(1 << 18), "Summon stage permits only Nano activation");
            foreach (var stage in TutorialStages.All.Where(s => s.Scene != TutorialScene.None))
                Assert.That(stage.AllowedInputs, Is.Zero, stage.Name);
            Assert.Throws<InvalidOperationException>(() => TutorialStages.Get(4, 7));
        }
        [TestCase(TutorialScene.BasicMove, 31.15, 13, 4)]
        [TestCase(TutorialScene.BasicCombatA, 12, 3, 2)]
        [TestCase(TutorialScene.BasicCombatB, 39.6, 8, 6)]
        [TestCase(TutorialScene.BasicCombatC, 45, 6, 5)]
        [TestCase(TutorialScene.InfectionA, 15, 2, 1)]
        [TestCase(TutorialScene.InfectionB, 33.1, 5, 4)]
        [TestCase(TutorialScene.InfectionC, 47.9, 6, 4)]
        [TestCase(TutorialScene.NanoPowerA, 14.5, 11, 1)]
        [TestCase(TutorialScene.NanoPowerA2, 5, 1, 0)]
        [TestCase(TutorialScene.NanoPowerB, 46.15, 14, 3)]
        public void FiniteScenesHaveSourceDurationsAndOrderedAudio(TutorialScene scene, double duration, int sounds, int voices)
        {
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var stage = content.Cinematics.Single(s => s.Scene == scene);
            Assert.That(stage.Timeline.duration, Is.EqualTo(duration).Within(.0001));
            int total = 0, spoken = 0;
            foreach (var track in stage.Timeline.GetOutputTracks().OfType<AudioTrack>())
            {
                var source = stage.Director.GetGenericBinding(track);
                Assert.That(source, Is.InstanceOf<AudioSource>(), track.name);
                Assert.That(track.GetClips().Select(c => c.start), Is.Ordered, track.name);
                foreach (var clip in track.GetClips())
                {
                    Assert.That(clip.start, Is.InRange(0d, duration), clip.displayName);
                    var audio = ((AudioPlayableAsset)clip.asset).clip;
                    Assert.That(audio, Is.Not.Null, clip.displayName);
                    total++;
                    if (source != stage.Dialogue) continue;
                    Assert.That(content.Audio.Count(a => a.English == audio), Is.EqualTo(1), clip.displayName);
                    spoken++;
                }
            }
            Assert.That(total, Is.EqualTo(sounds));
            Assert.That(spoken, Is.EqualTo(voices));
        }
        [Test]
        public void NativeInstanceBasisRoundTripsToUnityWithoutChangingScale()
        {
            var go = new GameObject("coordinate test");
            try
            {
                var value = JObject.Parse("{'translation':[-547,-105.4,655],'rotation':[0,0.70710677,0,0.70710677],'scale':[2,3,4]}");
                go.transform.localPosition = WorldMotionPublication.NativeVector(value["translation"]);
                go.transform.localRotation = WorldMotionPublication.NativeRotation(value["rotation"]);
                go.transform.localScale = WorldMotionPublication.Vector(value["scale"]);
                Assert.That(Vector3.Distance(TutorialController.ToWorld(go.transform.position), TutorialController.StartPosition), Is.LessThan(.0001));
                Assert.That(go.transform.localScale, Is.EqualTo(new Vector3(2, 3, 4)));
                Assert.That(Vector3.Distance(go.transform.forward, Vector3.left), Is.LessThan(.0001));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void TutorialSceneryRequiresAColliderOnlyForTerrainAndChecksBeforeMovingIt()
        {
            var root = new GameObject("Tutorial placement");
            var data = new TerrainData { heightmapResolution = 33 };
            try
            {
                var scenery = root.AddComponent<TutorialScenery>();
                scenery.Place();
                Assert.AreEqual(TutorialScenery.TransformPoint(Vector3.zero), root.transform.position);
                Assert.IsFalse(root.TryGetComponent<TerrainCollider>(out _));

                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var terrain = root.AddComponent<Terrain>();
                terrain.terrainData = data;
                Assert.Throws<InvalidOperationException>(() => scenery.Place());
                Assert.AreEqual(Vector3.zero, root.transform.position);
                Assert.AreSame(data, terrain.terrainData);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void ImportedTutorialHasExactTerrainAndCollisionWorld()
        {
            var content = FFOne.Content.ContentAssets.Load<TutorialContent>("Tutorial/Content");
            Assert.That(content, Is.Not.Null, "Missing Tutorial/Content asset.");
            Assert.That(content.World, Is.Null, "The obsolete monolithic prefab must not become a tutorial loading dependency.");
            Assert.That(content.ButtercupNano, Is.Not.Null);
            Assert.That(content.Actors.Select(a => a.NpcType), Does.Contain(2678));
            Assert.That(content.Actors.All(a => a.Model != null), Is.True);
            var selected = new GameObject("Tutorial streaming").AddComponent<WorldStreamer>();
            try
            {
                TutorialController.SelectTutorialScenes(selected);
                var cells = selected.AvailableTiles();
                Assert.That(cells.Select(t => t.Id), Is.EquivalentTo(new[]
                    { "map_10_00", "map_10_01", "map_11_00", "map_11_01", "map_12_00", "map_12_01" }));
                Assert.That(cells.All(t => WorldTileReference.Published(t.X, t.Z)), Is.True,
                    "Both the playable cell and the sunken skyline must come from editable scenes.");
                var plan = new WorldTilePlan();
                selected.Anchor = TutorialController.StartPosition;
                plan.Refresh(selected, WorldStreamer.LoadDistance);
                Assert.AreEqual("map_11_00", plan.Required[0].Tile.Id);
                Assert.AreEqual("map_01_01", TutorialScenery.Source(plan.Required[0].Tile).Id);
                var east = plan.Required.Single(t => t.Tile.Id == "map_12_00").Tile;
                Assert.AreEqual("map_00_01", TutorialScenery.Source(east).Id);
                Assert.AreEqual(new Vector2Int(12, 0), TutorialScenery.WorldGrid(new Vector2Int(0, 1)));
                Assert.AreEqual(plan.Required[0].Tile.Maximum.x, east.Minimum.x);
                Assert.AreEqual(plan.Required[0].Tile.Minimum.z, east.Minimum.z);
                Assert.True(plan.Required.Any(t => t.Tile.Id == "map_11_01"), "Genius Grove at the opening");
                selected.Anchor = TutorialController.ToWorld(907, 11, 715);
                plan.Refresh(selected, WorldStreamer.LoadDistance);
                Assert.True(plan.Required.Any(t => TutorialScenery.Source(t.Tile).Id == "map_02_01"), "Bridge panorama");
                selected.Anchor = TutorialController.ToWorld(596.12f, -133, 985.67f);
                plan.Refresh(selected, WorldStreamer.LoadDistance);
                Assert.AreEqual("map_11_00", plan.Required[0].Tile.Id);
                Assert.Zero(plan.Required[0].Distance, "The lair must retain its floor south of the grid.");
                Assert.That(WorldTileReference.All().Length, Is.EqualTo(170));
                foreach (var tile in WorldTileReference.All())
                    Assert.AreEqual(tile.Id is not ("map_01_01" or "map_10_00" or "map_11_00" or "map_12_00"),
                        selected.AllowsWater(tile.X, tile.Z), tile.Id);
                Assert.IsTrue(selected.AllowsWater(0, 1));
            }
            finally { UnityEngine.Object.DestroyImmediate(selected.gameObject); }
            foreach (var id in new[] { "map_00_01", "map_01_01", "map_02_01" })
                EnvironmentCellBinding.Read(id, scene =>
                {
                    foreach (var root in scene.GetRootGameObjects())
                        Assert.True(root.GetComponent<TutorialScenery>(), root.name);
                    return true;
                });
            EnvironmentCellBinding.Read("map_01_01", scene =>
            {
                // Includes the shore apartments, upper SCAMPER dock hull and colliders on tree prefabs.
                var colliders = scene.GetComponentsInChildren<MeshCollider>(true);
                // The sixteen clean water cells have their own surface beside the Fusion Matter.
                Assert.That(colliders, Has.Length.EqualTo(446));
                Assert.That(colliders.Count(c => c.gameObject.layer == SurfaceInfection.WaterLayer), Is.EqualTo(1));
                Assert.That(colliders.Count(c => c.gameObject.layer == SurfaceInfection.FusionMatterLayer), Is.EqualTo(1));
                Assert.True(colliders.All(c => c.sharedMesh));
                var terrain = NativeWorldColliderTests.AssertTerrain(scene);
                var layers = terrain.terrainData.terrainLayers;
                Assert.That(layers, Is.Not.Empty);
                Assert.True(layers.All(layer => layer && layer.diffuseTexture));
                if (terrain.materialTemplate)
                    Assert.That(terrain.materialTemplate.shader.name, Is.EqualTo("Universal Render Pipeline/Terrain/Lit"));
                Assert.That(terrain.transform.localPosition, Is.EqualTo(new Vector3(512, -300, 512)));
                return true;
            });
            Assert.That(content.Skybox, Is.Not.Null, "The Retrobution six-sided tutorial sky must be published.");
            Assert.That(content.Skybox.shader.name, Is.EqualTo("FFOne/TutorialSkybox"));
            foreach (string face in new[] { "Front", "Back", "Left", "Right", "Up", "Down" })
                Assert.That(content.Skybox.GetTexture("_" + face + "Tex"), Is.Not.Null, face);
        }
    }
}
