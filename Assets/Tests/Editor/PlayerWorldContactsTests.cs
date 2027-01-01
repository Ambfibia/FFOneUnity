using System.Collections;
using System.IO;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class PlayerWorldContactsTests
    {
        [Test]
        public void AuthoringKeepsTheSolidSurfaceAndRequiresALocalTrigger()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var host = new GameObject("Pad");
                SceneManager.MoveGameObjectToScene(host, scene);
                var surface = host.AddComponent<BoxCollider>();
                var pad = host.AddComponent<WorldSceneJumpPad>();
                pad.Power = 10;
                pad.Models = new[] { host.transform };
                Assert.False(surface.isTrigger);
                Assert.IsInstanceOf<SphereCollider>(pad.Volume);
                WorldCellPublication.ValidateObjects(scene);
                Assert.AreEqual(1, scene.GeometryCounts().colliders);
                pad.Volume.isTrigger = false;
                Assert.Throws<InvalidDataException>(() => WorldCellPublication.ValidateObjects(scene));
                pad.Volume.isTrigger = true;
                var other = new GameObject("Other");
                SceneManager.MoveGameObjectToScene(other, scene);
                pad.Volume = other.AddComponent<SphereCollider>();
                pad.Volume.isTrigger = true;
                Assert.Throws<InvalidDataException>(() => WorldCellPublication.ValidateObjects(scene));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [TestCase("shineni_Item")]
        [TestCase("shineni_buff")]
        [TestCase("shineni_challenge")]
        [TestCase("shineni_secret")]
        public void CollectibleUsesTheRootTrigger(string name)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Characters/Collectibles/Prefabs/{name}.prefab");
            var trigger = prefab.GetComponent<WorldTrigger>();
            var sphere = prefab.GetComponent<SphereCollider>();
            Assert.AreSame(sphere, trigger.Volume);
            Assert.True(sphere.enabled && sphere.isTrigger);
            Assert.AreEqual(.7f, sphere.radius);
            Assert.AreEqual(Vector3.up * .3f, sphere.center);
        }

        [UnityTest]
        public IEnumerator CapsuleTracksMovingAndOverlappingTriggersAcrossTeleportAndReactivation()
        {
            yield return new EnterPlayMode();
            var scene = SceneManager.CreateScene("Player contacts", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            var physics = scene.GetPhysicsScene();
            GameObject Place(string name)
            {
                var root = new GameObject(name);
                SceneManager.MoveGameObjectToScene(root, scene);
                return root;
            }

            void SimulateContacts()
            {
                Physics.SyncTransforms();
                // PhysX applies the controller's kinematic target at the end of the
                // first step. The next step reports the pairs at that position.
                physics.Simulate(Time.fixedDeltaTime);
                physics.Simulate(Time.fixedDeltaTime);
            }

            var player = Place("Local player");
            var motor = player.AddComponent<CharacterController>();
            NativePlayerMotor.Configure(motor);
            var contacts = player.AddComponent<PlayerWorldContacts>();
            var host = Place("Launcher");
            host.SetActive(false);
            var sphere = host.AddComponent<SphereCollider>();
            sphere.isTrigger = true;
            sphere.radius = .25f;
            sphere.center = Vector3.up * 1.5f;
            var launcher = host.AddComponent<WorldSceneLauncher>();
            launcher.Volume = sphere;
            host.SetActive(true);
            var ringObject = Place("Race ring");
            ringObject.SetActive(false);
            var ring = ringObject.AddComponent<WorldRaceRing>();
            ring.Volume = ringObject.AddComponent<SphereCollider>();
            ring.Volume.isTrigger = true;
            ringObject.SetActive(true);
            SimulateContacts();
            Assert.True(contacts.Touching(launcher), "Only the upper part of the controller intersects.");
            Assert.False(contacts.Touching(ring), "Hidden rings must not participate.");
            ring.Show(true);
            SimulateContacts();
            Assert.True(contacts.Touching(ring));
            Assert.True(contacts.Touching(launcher));
            host.transform.position = Vector3.right * 5;
            SimulateContacts();
            Assert.False(contacts.Touching(launcher));
            Assert.True(contacts.Touching(ring));
            ring.Show(false);
            ring.Show(true);
            Assert.False(contacts.Touching(ring), "Hiding the ring must retire the old contact immediately.");
            SimulateContacts();
            Assert.True(contacts.Touching(ring));
            NativePlayerMotor.Teleport(motor, host.transform.position);
            Assert.False(contacts.Touching(ring));
            SimulateContacts();
            Assert.True(contacts.Touching(launcher));
            var old = launcher.Launcher;
            launcher.enabled = false;
            launcher.enabled = true;
            Assert.False(old.Active);
            Assert.False(contacts.Touching(launcher));
            SimulateContacts();
            Assert.True(contacts.Touching(launcher));
            player.SetActive(false);
            Assert.False(contacts.Touching(launcher));
            player.SetActive(true);
            SimulateContacts();
            Assert.True(contacts.Touching(launcher));
            host.SetActive(false);
            Assert.False(contacts.Touching(launcher));

            var padObject = Place("Pad");
            padObject.SetActive(false);
            padObject.transform.position = motor.transform.position;
            var surface = padObject.AddComponent<BoxCollider>();
            surface.center = Vector3.down * .5f;
            var pad = padObject.AddComponent<WorldSceneJumpPad>();
            pad.Models = new[] { padObject.transform };
            pad.Power = 10;
            pad.Volume = padObject.AddComponent<SphereCollider>();
            pad.Volume.isTrigger = true;
            padObject.SetActive(true);
            SimulateContacts();
            Assert.True(contacts.Touching(pad));
            var contact = new JumpPadContact();
            contact.Update(pad.Pad, 1);
            Assert.AreEqual(0, contact.Consume(pad.Volume));
            Assert.AreEqual(10, contact.Consume(surface));
            contact.Update(pad.Pad, 2);
            Assert.AreEqual(0, contact.Consume(surface), "Staying in the volume must not rearm the pad.");
            motor.Move(Vector3.forward * 3);
            SimulateContacts();
            Assert.False(contacts.Touching(pad));
            contact.Update(null, 3);
            motor.Move(Vector3.back * 3);
            SimulateContacts();
            Assert.True(contacts.Touching(pad));
            contact.Update(pad.Pad, 4);
            contact.Update(pad.Pad, 7.1f);
            Assert.AreEqual(0, contact.Consume(surface), "The activation window must expire after three seconds.");
            var unload = SceneManager.UnloadSceneAsync(scene);
            while (!unload.isDone) yield return null;
        }

        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}
