using System.Collections;
using System.Reflection;
using FFOne.World;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class WorldCameraHandoffTests
    {
        [UnityTearDown]
        public IEnumerator LeavePlayMode()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator OnlyTheActiveCameraOwnsTheListenerAcrossHandoffs()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            yield return new EnterPlayMode();
            var lobby = new GameObject("Lobby").AddComponent<Camera>();
            var lobbyListener = lobby.gameObject.AddComponent<AudioListener>();
            var view = WorldCameraHandoff.Create("World", null, lobby, lobbyListener);
            var listener = view.GetComponent<AudioListener>();
            var handoff = view.GetComponent<WorldCameraHandoff>();

            void AssertWorldActive(bool active)
            {
                Assert.AreEqual(active, view.isActiveAndEnabled);
                Assert.AreEqual(active, listener.isActiveAndEnabled);
                Assert.AreEqual(!active, lobby.isActiveAndEnabled);
                Assert.AreEqual(!active, lobbyListener.isActiveAndEnabled);
            }

            AssertWorldActive(true);
            handoff.enabled = false;
            AssertWorldActive(false);
            yield return null;
            handoff.enabled = true;
            AssertWorldActive(true);
            view.gameObject.SetActive(false);
            AssertWorldActive(false);
            view.gameObject.SetActive(true);
            AssertWorldActive(true);

            listener.enabled = false;
            handoff.enabled = false;
            lobby.enabled = false;
            handoff.enabled = true;
            Assert.True(view.enabled);
            Assert.False(listener.enabled);
            Assert.False(lobbyListener.enabled);
            listener.enabled = true;
            Object.Destroy(handoff);
            yield return null;
            Assert.False(view.enabled);
            Assert.False(listener.enabled);
            Assert.False(lobby.enabled);
            Assert.True(lobbyListener.enabled);

            lobby.enabled = true;
            var scene = SceneManager.CreateScene("Temporary world");
            var next = WorldCameraHandoff.Create("Next world", null, lobby, lobbyListener);
            SceneManager.MoveGameObjectToScene(next.gameObject, scene);
            Assert.False(lobbyListener.enabled);
            yield return SceneManager.UnloadSceneAsync(scene);
            Assert.True(lobby.enabled);
            Assert.True(lobbyListener.enabled);
        }

        [UnityTest]
        public IEnumerator DisablingWorldSuspendsItsCameraAndOnlyItsOwnLoops()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            yield return new EnterPlayMode();
            var lobby = new GameObject("Lobby").AddComponent<Camera>();
            var listener = lobby.gameObject.AddComponent<AudioListener>();
            var world = new GameObject("World").AddComponent<NetworkWorldController>();
            var root = new GameObject("Owned world");
            root.transform.SetParent(world.transform);
            var view = WorldCameraHandoff.Create("View", root.transform, lobby, listener, world);
            var type = typeof(NetworkWorldController);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            type.GetField("ownedRoot", flags).SetValue(world, root);
            type.GetProperty(nameof(world.View)).SetValue(world, view);
            var clip = AudioClip.Create("Silent loop", 44100, 1, 44100, false);
            AudioSource Loop()
            {
                var source = root.AddComponent<AudioSource>();
                source.clip = clip;
                source.loop = true;
                source.Play();
                return source;
            }
            var engine = Loop();
            var inventory = Loop();
            var other = Loop();
            type.GetField("vehicleEngine", flags).SetValue(world, engine);
            type.GetField("computerLoop", flags).SetValue(world, inventory);
            world.enabled = false;
            Assert.True(listener.isActiveAndEnabled);
            Assert.False(view.isActiveAndEnabled);
            Assert.False(engine.loop);
            Assert.False(engine.clip);
            Assert.False(inventory.loop);
            Assert.False(inventory.clip);
            Assert.True(other.loop);
            Assert.AreSame(clip, other.clip);

            world.enabled = true;
            Assert.True(view.isActiveAndEnabled);
            Assert.False(listener.enabled);
            world.gameObject.SetActive(false);
            Assert.True(listener.enabled);
            world.gameObject.SetActive(true);
            Assert.True(view.isActiveAndEnabled);
            Assert.False(listener.enabled);
            view.gameObject.SetActive(false);
            world.enabled = false;
            world.enabled = true;
            Assert.False(view.gameObject.activeSelf);
            world.Stop();
            Object.Destroy(world.gameObject);
            Object.Destroy(clip);
            yield return null;
            Assert.True(listener.isActiveAndEnabled);
        }
    }
}
