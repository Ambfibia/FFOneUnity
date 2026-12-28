using System.Linq;
using FFOne.Editor;
using FFOne.Tutorial;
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
            var gap = new Vector3(547.58f, -106.1829f, 664.207f);
            var landing = new Vector3(566, -99, 665);
            var jump = TutorialStages.Get(0, 11);
            var turn = TutorialController.StartPosition + Vector3.forward * 5.5f;
            Assert.That(TutorialController.LimitLessonPosition(TutorialStages.Get(0, 9), turn), Is.EqualTo(turn));
            var boundary = TutorialController.LimitLessonPosition(jump, gap);
            Assert.That(Vector3.Distance(gap, boundary), Is.GreaterThan(2));
            Assert.That(boundary.y, Is.EqualTo(gap.y));
            Assert.That(TutorialController.LimitLessonPosition(jump, boundary), Is.EqualTo(boundary));
            Assert.That(TutorialController.LimitLessonPosition(TutorialStages.Get(0, 10), landing), Is.Not.EqualTo(landing));
            Assert.That(TutorialController.LimitLessonPosition(jump, landing), Is.EqualTo(landing));
            Assert.That(TutorialController.LimitLessonPosition(TutorialStages.Get(1, 0), gap), Is.EqualTo(gap));
        }

        [Test]
        public void SavedNativeSceneSupportsTheOriginalJumpLessonAndBridge()
        {
            string path = EnvironmentWorldWorkspace.ScenePath(TutorialController.WorldTileId);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            var player = new GameObject("native scene route probe");
            try
            {
                var roots = scene.GetRootGameObjects();
                var colliders = roots.SelectMany(r => r.GetComponentsInChildren<MeshCollider>(true)).ToArray();
                Assert.That(colliders.Length, Is.GreaterThanOrEqualTo(442));
                foreach (var c in colliders)
                {
                    Assert.That(c.sharedMesh, Is.Not.Null, c.name);
                    Assert.That(AssetDatabase.GetAssetPath(c.sharedMesh), Is.Empty, "External collision asset: " + c.name);
                    Assert.That(c.sharedMesh.HasPreBakeCollisionMesh(c.convex), Is.True, c.name);
                }
                // This editable terrain is a vegetation canvas; runtime disables
                // its approximate heightfield and uses the exact triangle surface.
                foreach (var c in roots.SelectMany(r => r.GetComponentsInChildren<TerrainCollider>(true))) c.enabled = false;
                Physics.SyncTransforms();
                foreach (var point in new[] { new Vector3(907, 14, 685), new Vector3(908, 14, 682) })
                    Assert.That(Physics.RaycastAll(point, Vector3.down, 4, ~0, QueryTriggerInteraction.Ignore)
                        .Any(h => h.collider.gameObject.scene == scene && h.normal.y > .9f && h.point.y > 11), Is.True, "Bridge support at " + point);
                player.transform.position = new Vector3(555.82f, -105, 654.2f);
                var motor = player.AddComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                VerifyBridgeApproach(motor, scene);
                NativePlayerMotor.Teleport(motor, new Vector3(555.82f, -105, 654.2f));
                var destination = new Vector3(566, -99, 665);
                var lesson = TutorialStages.Get(0, 11);
                float velocity = 0, age = 0; int jumps = 0;
                for (int tick = 0; tick < 800; tick++)
                {
                    var delta = Vector3.ProjectOnPlane(destination - player.transform.position, Vector3.up);
                    var proposed = player.transform.position + delta.normalized * .1f;
                    Assert.That(TutorialController.LimitLessonPosition(lesson, proposed), Is.EqualTo(proposed));
                    bool launch = NativePlayerMotor.IsGrounded(motor, velocity) && delta.magnitude > .15f;
                    if (launch) { velocity = 5.68f * NativePlayerMotor.JumpMultiplier; age = 0; jumps++; }
                    NativePlayerMotor.Step(motor, delta.magnitude > .15f ? delta.normalized * 6 : Vector3.zero,
                        ref velocity, ref age, 1f / 60, true, launch);
                    if (NativePlayerMotor.IsGrounded(motor, velocity) && Vector3.Distance(player.transform.position, destination) < 3) break;
                }
                Assert.That(jumps, Is.GreaterThan(0));
                Assert.That(NativePlayerMotor.IsGrounded(motor, velocity), Is.True);
                Assert.That(Vector3.Distance(player.transform.position, destination), Is.LessThan(3), "Saved native colliders must admit the ledge route.");
            }
            finally { Object.DestroyImmediate(player); EditorSceneManager.CloseScene(scene, true); }
        }

        static void VerifyBridgeApproach(CharacterController motor, UnityEngine.SceneManagement.Scene scene)
        {
            var guide = new Vector3(907, 11.09f, 685);
            NativePlayerMotor.Teleport(motor, new Vector3(907, 11.2f, 695));
            float velocity = 0, age = 0;
            for (int tick = 0; tick < 90; tick++)
                NativePlayerMotor.Step(motor, Vector3.back * 6, ref velocity, ref age, 1f / 60, false, false);
            Assert.That(Vector3.Distance(motor.transform.position, guide), Is.LessThan(1.3f), "Walk to Numbuh Two");
            var camera = guide + new Vector3(0, 3, 9);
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
                foreach (var terrain in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<TerrainCollider>(true)))
                    terrain.enabled = false;
                player.transform.position = new Vector3(x, y, z);
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                Assert.That(NativePlayerMotor.IsGrounded(motor, 0), Is.True);

                var direction = new Vector3(targetX - x, 0, targetZ - z).normalized;
                const float jumpSpeed = 5.68f * NativePlayerMotor.JumpMultiplier;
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
