using System.Linq;
using FFOne.Editor;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class NativeAuthoredCollisionTests
    {
        [Test]
        public void MovementLessonKeepsTheCliffGapOutsideTheRouteUntilCombat()
        {
            var gap = TutorialController.ToWorld(547.58f, -106.1829f, 664.207f);
            var landing = TutorialController.ToWorld(566, -99, 665);
            var jump = TutorialStages.Get(0, 11);
            var turn = TutorialController.StartPosition + TutorialScenery.Rotation * Vector3.forward * 5.5f;
            Assert.That(TutorialController.LimitLessonPosition(TutorialStages.Get(0, 9), turn), Is.EqualTo(turn));
            var boundary = TutorialController.LimitLessonPosition(jump, gap);
            Assert.That(Vector3.Distance(gap, boundary), Is.GreaterThan(2));
            Assert.That(boundary.y, Is.EqualTo(gap.y));
            Assert.That(TutorialController.LimitLessonPosition(jump, boundary), Is.EqualTo(boundary));
            Assert.That(TutorialController.LimitLessonPosition(TutorialStages.Get(0, 10), landing), Is.Not.EqualTo(landing));
            Assert.That(TutorialController.LimitLessonPosition(jump, landing), Is.EqualTo(landing));
            Assert.That(TutorialController.LimitLessonPosition(TutorialStages.Get(1, 0), gap), Is.EqualTo(gap));
        }

        internal static TerrainCollider PlaceTutorialGeometry(UnityEngine.SceneManagement.Scene scene)
        {
            var terrain = NativeWorldColliderTests.AssertTerrain(scene);
            var ground = terrain.GetComponent<TerrainCollider>();
            var source = terrain.terrainData;
            var origin = terrain.transform.position;
            var start = TutorialController.ToAuthored(TutorialController.StartPosition) - origin;
            int x = Mathf.RoundToInt(start.x / source.heightmapScale.x);
            int z = Mathf.RoundToInt(start.z / source.heightmapScale.z);
            int last = source.heightmapResolution - 1;
            float startHeight = source.GetHeight(x, z);
            float oppositeHeight = source.GetHeight(last - x, last - z);

            foreach (var root in scene.GetRootGameObjects())
                root.GetComponent<TutorialScenery>().Place();

            var rotated = terrain.terrainData;
            Assert.AreNotSame(source, rotated);
            Assert.AreSame(rotated, ground.terrainData);
            Assert.False(AssetDatabase.Contains(rotated));
            Assert.True(AssetDatabase.Contains(source));
            Assert.AreEqual(startHeight, source.GetHeight(x, z));
            Assert.AreEqual(oppositeHeight, source.GetHeight(last - x, last - z));
            Assert.That(rotated.GetHeight(last - x, last - z), Is.EqualTo(startHeight).Within(.02f));
            Assert.That(rotated.GetHeight(x, z), Is.EqualTo(oppositeHeight).Within(.02f));
            return ground;
        }

        [Test]
        public void SavedNativeSceneSupportsTheOriginalJumpLessonAndBridge()
        {
            string path = EnvironmentWorldWorkspace.ScenePath(TutorialController.WorldTileId);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            GameObject player = null;
            TerrainData rotated;
            try
            {
                var ground = PlaceTutorialGeometry(scene);
                rotated = ground.terrainData;
                var colliders = scene.GetComponentsInChildren<Collider>(true);
                Assert.That(colliders.Count(c => c is MeshCollider || c == ground), Is.GreaterThanOrEqualTo(442));
                int apartments = 0;
                foreach (var c in colliders.OfType<MeshCollider>())
                {
                    Assert.That(c.sharedMesh, Is.Not.Null, c.name);
                    if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(c.sharedMesh)))
                    {
                        string prefab = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(c.gameObject);
                        if (prefab.StartsWith("Assets/Environment/Buildings/Residential/", System.StringComparison.Ordinal))
                        {
                            Assert.True(c.enabled && !c.convex && !c.isTrigger && c.sharedMesh.HasPreBakeCollisionMesh(false), prefab);
                            apartments++;
                        }
                        else WorldSourceBindingsTests.AssertTree(c, prefab);
                        continue;
                    }
                    Assert.That(c.sharedMesh.HasPreBakeCollisionMesh(c.convex), Is.True, c.name);
                }
                Assert.AreEqual(3, apartments, "Northern shoreline");
                Physics.SyncTransforms();
                foreach (var point in new[] { TutorialController.ToWorld(907, 14, 685), TutorialController.ToWorld(908, 14, 682) })
                    Assert.That(Physics.RaycastAll(point, Vector3.down, 4, ~0, QueryTriggerInteraction.Ignore)
                        .Any(h => h.collider.gameObject.scene == scene && h.normal.y > .9f && h.point.y > 11), Is.True, "Bridge support at " + point);
                player = new GameObject("native scene route probe");
                var approach = TutorialController.ToWorld(555.82f, -105, 654.2f);
                player.transform.position = approach;
                var motor = player.AddComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                VerifyBridgeApproach(motor, scene);
                NativePlayerMotor.Teleport(motor, approach);
                var destination = TutorialController.ToWorld(566, -99, 665);
                var lesson = TutorialStages.Get(0, 11);
                float velocity = 0, age = 0; int jumps = 0;
                for (int tick = 0; tick < 800; tick++)
                {
                    var delta = Vector3.ProjectOnPlane(destination - player.transform.position, Vector3.up);
                    var proposed = player.transform.position + delta.normalized * .1f;
                    Assert.That(TutorialController.LimitLessonPosition(lesson, proposed), Is.EqualTo(proposed));
                    bool launch = NativePlayerMotor.IsGrounded(motor, velocity) && delta.magnitude > .15f;
                    if (launch) { velocity = NativePlayerMotor.JumpSpeed; age = 0; jumps++; }
                    NativePlayerMotor.Step(motor, delta.magnitude > .15f ? delta.normalized * 6 : Vector3.zero,
                        ref velocity, ref age, 1f / 60, true, launch);
                    if (NativePlayerMotor.IsGrounded(motor, velocity) && Vector3.Distance(player.transform.position, destination) < 3) break;
                }
                Assert.That(jumps, Is.GreaterThan(0));
                Assert.That(NativePlayerMotor.IsGrounded(motor, velocity), Is.True);
                Assert.That(Vector3.Distance(player.transform.position, destination), Is.LessThan(3), "Saved native colliders must admit the ledge route.");
            }
            finally { Object.DestroyImmediate(player); EditorSceneManager.CloseScene(scene, true); }
            Assert.False(rotated, "Closing a preview scene must release the private terrain copy.");
        }

        static void VerifyBridgeApproach(CharacterController motor, UnityEngine.SceneManagement.Scene scene)
        {
            var guide = TutorialController.ToWorld(907, 11.09f, 685);
            NativePlayerMotor.Teleport(motor, TutorialController.ToWorld(907, 11.2f, 695));
            float velocity = 0, age = 0;
            var direction = TutorialScenery.Rotation * Vector3.back;
            for (int tick = 0; tick < 90; tick++)
                NativePlayerMotor.Step(motor, direction * 6, ref velocity, ref age, 1f / 60, false, false);
            Assert.That(Vector3.Distance(motor.transform.position, guide), Is.LessThan(1.3f), "Walk to Numbuh Two");
            var camera = guide + TutorialScenery.Rotation * new Vector3(0, 3, 9);
            var sight = guide + Vector3.up - camera;
            Assert.False(Physics.RaycastAll(camera, sight.normalized, sight.magnitude, ~0, QueryTriggerInteraction.Ignore)
                .Any(hit => hit.collider.gameObject.scene == scene), "The dock must not intercept clicks on Numbuh Two.");
        }

        [TestCase("map_01_01", 537.6356f, -104.9394f, 645.55f, 536.25f, 644.75f, false, false)]
        [TestCase("map_01_01", 540.75f, -105.9637f, 667.6f, 540.75f, 666f, false, false)]
        [TestCase("map_03_06", 1850.539f, -49.9232f, 3293.254f, 1849.739f, 3294.64f, false, true)]
        [TestCase("map_07_08", 3965.725f, -56.8618f, 4385.519f, 3967.27f, 4385.933f, true, false)]
        [TestCase("map_07_08", 3963.035f, -56.8824f, 4136.343f, 3962.621f, 4137.888f, true, false)]
        public void CanBackOutAfterEnteringNarrowScenery(string cell, float x, float y, float z,
            float targetX, float targetZ, bool jumpIn, bool jumpOut)
        {
            var path = EnvironmentWorldWorkspace.ScenePath(cell);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            var player = new GameObject("scenery clearance probe");
            try
            {
                NativeWorldColliderTests.AssertTerrain(scene);
                player.transform.position = new Vector3(x, y, z);
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                Assert.That(NativePlayerMotor.IsGrounded(motor, 0), Is.True);

                var direction = new Vector3(targetX - x, 0, targetZ - z).normalized;
                const float jumpSpeed = NativePlayerMotor.JumpSpeed;
                float vertical = jumpIn ? jumpSpeed : 0;
                float age = 0;
                for (int tick = 0; tick < 30; tick++)
                {
                    var towards = new Vector3(targetX, player.transform.position.y, targetZ) - player.transform.position;
                    var velocity = towards.magnitude > .16f && tick < 28 ? towards.normalized * 6 : Vector3.zero;
                    NativePlayerMotor.Step(motor, velocity, ref vertical, ref age, 1f / 60, jumpIn, jumpIn && tick == 0);
                }

                // Keep the existing contacts. Teleporting here would reset PhysX's controller state.
                var turn = player.transform.position;
                if (jumpOut)
                {
                    Assert.That(NativePlayerMotor.IsGrounded(motor, vertical), Is.True);
                    vertical = jumpSpeed;
                    age = 0;
                }
                for (int tick = 0; tick < 30; tick++)
                    NativePlayerMotor.Step(motor, -direction * 6, ref vertical, ref age, 1f / 60, false, jumpOut && tick == 0);
                Assert.That(Vector3.Dot(turn - player.transform.position, direction), Is.GreaterThan(1),
                    $"Could not walk back from {turn} in {cell}");
            }
            finally
            {
                Object.DestroyImmediate(player);
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void CameraKeepsItsNearPlaneOutOfACliff()
        {
            var root = new GameObject("camera clearance regression"); root.transform.position = Vector3.one * 10000;
            try
            {
                var player = new GameObject("player"); player.transform.SetParent(root.transform, false);
                var wall = new GameObject("cliff", typeof(BoxCollider)); wall.transform.SetParent(root.transform, false);
                wall.transform.localPosition = new Vector3(0, 1.6f, -3); wall.GetComponent<BoxCollider>().size = new Vector3(20, 10, .1f);
                var camera = new GameObject("camera", typeof(Camera)).GetComponent<Camera>(); camera.transform.SetParent(root.transform, false);
                camera.fieldOfView = 45; camera.nearClipPlane = .15f; camera.aspect = 16f / 9;
                Physics.SyncTransforms();
                var focus = player.transform.position + Vector3.up * 1.6f;
                var offset = NativePlayerCamera.ResolveOffset(camera, player.transform, focus, Vector3.back * 6);
                Assert.That(offset.magnitude, Is.InRange(2.5f, 2.8f));
                Assert.That(Physics.CheckSphere(focus + offset, .19f, ~0, QueryTriggerInteraction.Ignore), Is.False);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
