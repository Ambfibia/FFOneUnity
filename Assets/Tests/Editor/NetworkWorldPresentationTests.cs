using ContentPaths = FFOne.Content.ContentPaths;
using System.Collections;
using System.IO;
using FFOne.Creation;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class NetworkWorldPresentationTests
    {
        GameObject owner, previousCamera, light;
        RenderTexture target;

        [Test]
        public void CastBufferGrowsAndIgnoresOldHitsAfterShorterQuery()
        {
            var owner = new GameObject("Cast buffer test");
            try
            {
                const int layer = 30;
                var origin = new Vector3(-10000, 8000, -10000);
                for (int i = 1; i <= 40; i++)
                {
                    var go = new GameObject("Target");
                    go.layer = layer;
                    go.transform.SetParent(owner.transform);
                    go.transform.position = origin + Vector3.forward * i * 2;
                    go.AddComponent<BoxCollider>();
                }
                Physics.SyncTransforms();
                var hits = new WorldCastBuffer();
                var ray = new Ray(origin, Vector3.forward);
                var ordered = hits.Ray(ray, 90, QueryTriggerInteraction.Collide, sorted: true);
                Assert.AreEqual(40, ordered.Length);
                for (int i = 1; i < ordered.Length; i++) Assert.Less(ordered[i - 1].distance, ordered[i].distance);
                Assert.AreEqual(2, hits.Ray(ray, 5, QueryTriggerInteraction.Collide).Length);
                Assert.AreEqual(40, new WorldCastBuffer().Sphere(origin, .1f, Vector3.forward, 90).Length);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [UnityTest]
        public IEnumerator ImportedOverworldLoadsAtServerPositionAndRestoresPresentation()
        {
            yield return new EnterPlayMode();
            // Keep the user's editor scenes intact. This scene lives only in Play Mode.
            var scenario = SceneManager.CreateScene("Network world presentation");
            Assert.True(SceneManager.SetActiveScene(scenario));
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair"), EyeColor = 1 },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
            var entry = new WorldEntry();
            void Set(string name, int value) => typeof(WorldEntry).GetProperty(name).SetValue(entry, value);
            // Current RustyFusion's authoritative post-tutorial snapshot, captured by the isolated live smoke.
            Set("MapNumber", 0); Set("X", 632032); Set("Y", 187177); Set("Z", -5500); Set("Angle", -45);
            light = new GameObject("World acceptance light", typeof(Light));
            light.GetComponent<Light>().type = LightType.Directional;
            light.transform.rotation = Quaternion.LookRotation(new Vector3(.89370085f, -.30901706f, -.32528046f));
            previousCamera = new GameObject("Previous presentation", typeof(Camera), typeof(AudioListener));
            var previous = previousCamera.GetComponent<Camera>();
            previous.enabled = true;
            owner = new GameObject("World acceptance");
            var world = owner.AddComponent<NetworkWorldController>();
            var sceneWorld = new GameObject("World");
            sceneWorld.SetActive(false);
            sceneWorld.transform.SetParent(owner.transform, false);
            world.Begin(character, entry, sceneWorld.AddComponent<WorldStreamer>());
            Assert.That(previous.enabled, Is.False);
            Assert.That(world.Player.position, Is.EqualTo(WorldCoordinates.FromServer(entry.X, entry.Y, entry.Z)));
            Assert.That(world.Player.eulerAngles.y, Is.EqualTo(135).Within(.001f));
            Assert.That(world.MovementEnabled, Is.False, "Loading must not emit gameplay movement before server acknowledgement.");
            float deadline = Time.realtimeSinceStartup + 120;
            while (!world.IsReady)
            {
                Assert.That(world.LastError, Is.Null.Or.Empty);
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "Native tile admission timed out.");
                yield return null;
            }
            Assert.That(world.Stream.ResidentTiles, Is.InRange(1, WorldStreamer.MaximumRoots));
            Assert.That(world.Stream.ColliderCount, Is.GreaterThan(0));
            yield return null;
            var sky = world.View.GetComponent<Skybox>();
            Assert.AreEqual(1f, sky.material.GetFloat("_FusionStarScale"), "Future sky at the server spawn");
            Assert.AreEqual(scenario, SceneManager.GetActiveScene());
            TutorialPlayerEquipment.Equip(world.Player);
            Assert.That(world.Player.GetComponent<TutorialPlayerEquipment>(), Is.Not.Null, "Mecanim rig must expose the exact temporary weapon socket.");
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                target = new RenderTexture(1264, 681, 24); target.Create(); world.View.targetTexture = target;
                yield return null; yield return null;
                var previousTarget = RenderTexture.active;
                var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                try
                {
                    RenderTexture.active = target; picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); picture.Apply();
                    Directory.CreateDirectory(ContentPaths.FilePath("Logs/MigrationPreview")); File.WriteAllBytes(ContentPaths.FilePath("Logs/MigrationPreview/network-world.png"), picture.EncodeToPNG());
                }
                finally { RenderTexture.active = previousTarget; Object.Destroy(picture); }
                world.View.targetTexture = null;
            }
            // At this corner two cells enter while two old ones are still in the
            // unload band. Keeping both old ones would require ten resident roots.
            foreach (float x in new[] { 5876f, 5888f, 5900f })
            {
                world.Stream.Anchor = new Vector3(x, 0, 5888);
                deadline = Time.realtimeSinceStartup + 120;
                do
                {
                    yield return null;
                    Assert.That(world.LastError, Is.Null.Or.Empty);
                    Assert.Less(Time.realtimeSinceStartup, deadline, $"Blocked streaming at X={x}");
                    Assert.LessOrEqual(world.Stream.MaximumObservedRoots, WorldStreamer.MaximumRoots);
                } while (!world.IsReady);
                Assert.IsTrue(world.Stream.CanMove);
            }
            CollectionAssert.Contains(world.Stream.LoadedTileIds, "map_12_12");
            yield return null;
            Assert.AreEqual(.5f, sky.material.GetFloat("_FusionStarScale"), "Past sky after streaming");
            Assert.AreEqual(scenario, SceneManager.GetActiveScene());
            world.SetServerPosition(-100, -100, 0);
            Assert.That(world.LastError, Does.Contain("no imported world"));
            Assert.That(world.MovementEnabled, Is.False);
            world.Stop();
            Assert.That(previous.enabled, Is.True);
            yield return null;
            Assert.IsFalse(sceneWorld.activeSelf);
            Assert.AreEqual(0, sceneWorld.GetComponent<WorldStreamer>().ResidentTiles);
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (owner) Object.Destroy(owner);
            if (previousCamera) Object.Destroy(previousCamera);
            if (light) Object.Destroy(light);
            if (target) { target.Release(); Object.Destroy(target); }
            yield return null;
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}
