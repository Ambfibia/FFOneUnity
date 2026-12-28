using System.Collections;
using FFOne.UI;
using FFOne.World;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class LegacyGameplayCameraInputTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void WarpReleasesTheNpcCloseupBeforeMovementStops(bool wallBehind)
        {
            var root = new GameObject("Portal camera");
            var camera = new ConversationCamera();
            try
            {
                root.transform.position = new Vector3(-8000, 8000, -8000);
                Transform Child(string name)
                {
                    var child = new GameObject(name).transform;
                    child.SetParent(root.transform, false);
                    return child;
                }
                var player = Child("Player");
                var body = player.gameObject.AddComponent<MeshRenderer>();
                var speaker = Child("Portal");
                speaker.localPosition = Vector3.forward * 2;
                var view = Child("Camera").gameObject.AddComponent<Camera>();
                view.fieldOfView = 45;
                view.nearClipPlane = .1f;
                if (wallBehind)
                {
                    var wall = Child("Wall").gameObject.AddComponent<BoxCollider>();
                    wall.transform.localPosition = new Vector3(0, 2, -1);
                    wall.size = new Vector3(8, 5, .3f);
                    Physics.SyncTransforms();
                }
                camera.Frame(view, player, speaker, 2);
                Assert.True(body.forceRenderingOff);
                camera.FrameWarp(view, player, 0);
                Assert.False(body.forceRenderingOff);
                Assert.True(float.IsNegativeInfinity(camera.HeadTop));
                foreach (float height in new[] { 0, 2f })
                {
                    var point = view.WorldToViewportPoint(player.position + Vector3.up * height);
                    Assert.Greater(point.z, 0);
                    Assert.That(point.y, Is.InRange(.1f, .9f));
                }
            }
            finally
            {
                camera.Restore();
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(4f / 3f)]
        [TestCase(16f / 9f)]
        public void NanoRewardClearsTheWallAndRestoresThePlayer(float aspect)
        {
            var root = new GameObject("Reward in a lair");
            var camera = new ConversationCamera();
            try
            {
                root.transform.position = new Vector3(-8000, 8000, -8000);
                var player = Child("Player");
                var body = player.gameObject.AddComponent<MeshRenderer>();
                var companion = Child("Active Nano").gameObject.AddComponent<MeshRenderer>();
                var reward = Child("New Nano");
                var view = Child("Camera").gameObject.AddComponent<Camera>();
                view.aspect = aspect;
                view.nearClipPlane = .1f;
                var wall = Child("Wall").gameObject.AddComponent<BoxCollider>();
                wall.transform.localPosition = new Vector3(0, 2, 1.2f);
                wall.size = new Vector3(12, 5, .3f);
                Physics.SyncTransforms();
                var offset = GameplayUiController.ResolveRewardOffset(view, player);
                Assert.That(offset.z, Is.LessThan(1));
                Assert.That(offset.y, Is.EqualTo(3).Within(.01f));
                reward.position = player.position + offset;
                reward.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(-offset, Vector3.up));
                var nearby = Child("NPC between camera and player").gameObject.AddComponent<NetworkEntityView>();
                nearby.Entity = new Network.WorldEntity { Kind = Network.WorldEntityKind.Npc, Id = 1, Hp = 100 };
                nearby.transform.position = player.position + reward.forward * 3;
                var obstruction = nearby.gameObject.AddComponent<MeshRenderer>();
                var distant = Child("Bystander outside shot").gameObject.AddComponent<NetworkEntityView>();
                distant.Entity = new Network.WorldEntity { Kind = Network.WorldEntityKind.Player, Id = 2, Hp = 100 };
                distant.transform.position = player.position + reward.right * 8;
                var background = distant.gameObject.AddComponent<MeshRenderer>();
                var actors = new[] { nearby, distant };
                camera.FrameReward(view, player, reward, companion.gameObject, 0, actors);
                Assert.IsTrue(companion.forceRenderingOff);
                Assert.IsFalse(body.forceRenderingOff);
                Assert.IsTrue(obstruction.forceRenderingOff);
                Assert.IsFalse(background.forceRenderingOff);
                camera.FrameReward(view, player, reward, companion.gameObject, 5, actors);
                var point = view.WorldToViewportPoint(reward.position);
                Assert.That(point.x, Is.InRange(.2f, .48f));
                Assert.That(point.y, Is.InRange(.16f, .84f));
                Assert.That(point.z, Is.GreaterThan(0));
                Assert.IsTrue(body.forceRenderingOff);
                camera.Restore();
                Assert.IsFalse(obstruction.forceRenderingOff);
                Assert.IsFalse(body.forceRenderingOff);
                Assert.IsFalse(companion.forceRenderingOff);

                Transform Child(string name)
                {
                    var child = new GameObject(name).transform;
                    child.SetParent(root.transform, false);
                    return child;
                }
            }
            finally
            {
                camera.Restore();
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(true, 769)]
        [TestCase(false, 637)]
        [TestCase(false, 2446)]
        [TestCase(false, 639)]
        [TestCase(false, 640)]
        [TestCase(false, 690)]
        [TestCase(false, 1386)]
        [TestCase(false, 3134)]
        [TestCase(false, 3193)]
        public void TutorialAndFixedStationsApproachWithoutTurningTheSpeaker(bool tutorial, int npcType)
        {
            var definition = WorldNpcCatalog.Load().Find(npcType);
            var player = new GameObject("Player");
            var speaker = new GameObject("Speaker");
            var camera = new GameObject("Conversation camera");
            var conversation = new ConversationCamera();
            try
            {
                var view = camera.AddComponent<Camera>();
                view.enabled = false;
                speaker.transform.position = Vector3.one * 1000;
                player.transform.position = speaker.transform.position + Vector3.right * 4;
                var start = player.transform.position + Vector3.back * 3 + Vector3.up;
                view.transform.position = start;
                var heading = speaker.transform.rotation = Quaternion.Euler(0, 37, 0);
                void Advance() => conversation.Frame(view, player.transform, speaker.transform, 1.8f,
                    tutorial: tutorial, delta: ConversationCamera.ApproachTime / 2, turnSpeaker: !definition.FixedConversationHeading);
                Advance();
                var halfway = view.transform.position;
                Assert.That(Quaternion.Angle(speaker.transform.rotation, heading), Is.LessThan(.01f));
                Advance();
                Assert.That(Vector3.Distance(start, halfway), Is.GreaterThan(.1f));
                Assert.That(Vector3.Distance(halfway, view.transform.position), Is.GreaterThan(.1f));
                Assert.That(Quaternion.Angle(speaker.transform.rotation, heading), Is.LessThan(.01f));
                if (!tutorial)
                {
                    var direct = Vector3.ProjectOnPlane(start - speaker.transform.position, Vector3.up).normalized;
                    var end = Vector3.ProjectOnPlane(view.transform.position - speaker.transform.position, Vector3.up);
                    Assert.That(Vector3.Dot(direct, end.normalized), Is.GreaterThan(.999f));
                    Assert.That(Vector3.Distance(halfway, Vector3.Lerp(start, view.transform.position, .5f)), Is.LessThan(.001f));
                }
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(camera);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(670)]  // Dexbot warp agent
        [TestCase(681)]  // Human warp agent
        [TestCase(769)]  // Mission giver
        [TestCase(1029)] // Vendor
        [TestCase(3206)] // Item combination agent
        public void ServiceCharactersStillTurnDuringConversations(int npcType)
        {
            Assert.That(WorldNpcCatalog.Load().Find(npcType).FixedConversationHeading, Is.False);
        }

        [Test]
        public void ClosingASideConversationDoesNotOrbitTheNewFocus()
        {
            var player = new GameObject("Player");
            var speaker = new GameObject("Speaker");
            var camera = new GameObject("Camera");
            var conversation = new ConversationCamera();
            try
            {
                var view = camera.AddComponent<Camera>();
                player.transform.position = Vector3.one * 1000;
                speaker.transform.position = player.transform.position + Vector3.right * 6;
                var focus = player.transform.position + Vector3.up;
                var offset = Vector3.back * 5;
                conversation.Frame(view, player.transform, speaker.transform, 1.8f);
                var start = view.transform.position;
                var end = focus + offset;
                conversation.FollowPlayer(view, player.transform, focus, offset, Quaternion.identity, .175f);
                Assert.That(Vector3.Distance(view.transform.position, Vector3.Lerp(start, end, .5f)), Is.LessThan(.001f));
                conversation.FollowPlayer(view, player.transform, focus, offset, Quaternion.identity, .175f);
                Assert.That(view.transform.position, Is.EqualTo(end));
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(camera);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(16f / 9)]
        [TestCase(4f / 3)]
        public void ConversationFramesTheSpeakerWithoutChangingZoomAndRestoresOnlyItsOwnOverrides(float aspect)
        {
            var player = new GameObject("Local avatar");
            var speaker = new GameObject("Speaker");
            var companion = new GameObject("Nano");
            var cameraObject = new GameObject("Conversation view");
            var conversation = new ConversationCamera();
            try
            {
                var view = cameraObject.AddComponent<Camera>();
                view.enabled = false;
                view.fieldOfView = 45;
                view.aspect = aspect;
                var body = player.AddComponent<MeshRenderer>();
                var equipment = new GameObject("Hidden equipment");
                equipment.transform.SetParent(player.transform);
                var hidden = equipment.AddComponent<MeshRenderer>();
                hidden.forceRenderingOff = true;
                var nano = companion.AddComponent<MeshRenderer>();
                speaker.transform.position = new Vector3(0, 10000, 0);
                speaker.transform.rotation = Quaternion.Euler(0, 57, 0);
                foreach (float height in new[] { 1f, 1.8f, 3f })
                {
                    conversation.Frame(view, player.transform, speaker.transform, height, companion);
                    var top = view.WorldToViewportPoint(speaker.transform.position + Vector3.up * height);
                    Assert.That(top.x, Is.EqualTo(.5f).Within(.002));
                    Assert.That(top.y, Is.InRange(.56f, .65f));
                    Assert.That(view.fieldOfView, Is.EqualTo(45));
                    Assert.That(body.forceRenderingOff && nano.forceRenderingOff, Is.True);
                    conversation.Restore();
                    Assert.That(body.forceRenderingOff || nano.forceRenderingOff, Is.False);
                    Assert.That(hidden.forceRenderingOff, Is.True);
                }
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(companion);
            }
        }

        [Test]
        public void ClosingDuringApproachReturnsSmoothlyAndRevealsPlayerImmediately()
        {
            var player = new GameObject("Player");
            var speaker = new GameObject("Speaker");
            var cameraObject = new GameObject("Camera");
            var conversation = new ConversationCamera();
            try
            {
                var view = cameraObject.AddComponent<Camera>();
                var body = player.AddComponent<MeshRenderer>();
                player.transform.position = new Vector3(1000, 1000, 1000);
                speaker.transform.position = player.transform.position + Vector3.forward * 3;
                Vector3 focus = player.transform.position + Vector3.up;
                Vector3 offset = Vector3.back * 5;
                view.transform.position = focus + offset;
                conversation.Frame(view, player.transform, speaker.transform, 1.8f, delta: ConversationCamera.ApproachTime / 2);
                float halfway = Vector3.Distance(view.transform.position, focus + offset);
                Assert.That(halfway, Is.InRange(1f, 4f));
                Assert.That(body.forceRenderingOff, Is.True);
                conversation.FollowPlayer(view, player.transform, focus, offset, Quaternion.identity, .12f);
                Assert.That(body.forceRenderingOff, Is.False);
                Assert.That(Vector3.Distance(view.transform.position, focus + offset), Is.InRange(.1f, halfway - .1f));
                conversation.FollowPlayer(view, player.transform, focus, offset, Quaternion.identity, .3f);
                Assert.That(view.transform.position, Is.EqualTo(focus + offset));
                Assert.That(float.IsFinite(conversation.HeadTop), Is.False);
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(player);
            }
        }

        [Test]
        public void CloseZoomLowersFocusWithoutChangingTheNormalView()
        {
            Assert.That(LegacyGameplayCameraInput.FocusAtDistance(1), Is.EqualTo(1));
            Assert.That(LegacyGameplayCameraInput.FocusAtDistance(3), Is.EqualTo(1.5f).Within(.001f));
            Assert.That(LegacyGameplayCameraInput.FocusAtDistance(5), Is.EqualTo(2));
            Assert.That(LegacyGameplayCameraInput.FocusAtDistance(15), Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator MovementAndAttackInterruptWarpAway()
        {
            // InputAction.IsPressed tracks player updates, not editor device state.
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var keys = InputSystem.AddDevice<Keyboard>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var forward = GameplayInput.Map.FindAction("Up", true);
            var fire = GameplayInput.Map.FindAction("Fire1", true);
            bool moving = forward.enabled, firing = fire.enabled;
            try
            {
                forward.Enable();
                fire.Enable();
                InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
                yield return null;
                Assert.That(GameplayInput.Held(GameplayAction.Fire1), Is.True);
                Assert.That(GameplayUiController.WarpInputInterrupted(), Is.True);
                InputSystem.QueueStateEvent(mouse, new MouseState());
                yield return null;
                InputSystem.QueueStateEvent(keys, new KeyboardState(Key.W));
                yield return null;
                Assert.That(GameplayInput.Held(GameplayAction.Up), Is.True);
                Assert.That(GameplayUiController.WarpInputInterrupted(), Is.True);
            }
            finally
            {
                if (!moving) forward.Disable();
                if (!firing) fire.Disable();
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(keys);
            }
            yield return new ExitPlayMode();
        }

        [Test]
        public void ScrollAxesMoveTheCameraThroughTheGameplayBindings()
        {
            var mouse = InputSystem.AddDevice<Mouse>();
            var zoomIn = GameplayInput.Map.FindAction("ZoomIn", true);
            var zoomOut = GameplayInput.Map.FindAction("ZoomOut", true);
            bool wasIn = zoomIn.enabled, wasOut = zoomOut.enabled;
            try
            {
                zoomIn.Enable();
                zoomOut.Enable();
                InputState.Change(mouse.scroll, Vector2.up * 120);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(4.4f).Within(.0001));
                InputState.Change(mouse.scroll, Vector2.down);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(5.6f).Within(.0001));
                InputState.Change(mouse.scroll, Vector2.up * 30);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(4.85f).Within(.0001));
                InputState.Change(mouse.scroll, Vector2.down * 240);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(6.2f).Within(.0001));

                var camera = new LegacyGameplayCameraInput();
                float distance = camera.UpdateDistance(5, 1f / 60);
                Assert.That(distance, Is.InRange(5.01f, 6.19f));
                InputState.Change(mouse.scroll, Vector2.up);
                distance = camera.UpdateDistance(distance, 1f / 60);
                InputState.Change(mouse.scroll, Vector2.zero);
                for (int i = 0; i < 30; i++) distance = camera.UpdateDistance(distance, 1f / 60);
                Assert.That(distance, Is.EqualTo(5.6f).Within(.001f), "Consecutive ticks must accumulate on the desired distance.");
            }
            finally
            {
                if (!wasIn) zoomIn.Disable();
                if (!wasOut) zoomOut.Disable();
                InputSystem.RemoveDevice(mouse);
            }
        }

        [Test]
        public void ZoomUsesDetentsAndClampsBothControlsAtCameraLimits()
        {
            Assert.That(LegacyGameplayCameraInput.InitialDistance, Is.EqualTo(5));
            Assert.That(LegacyGameplayCameraInput.Zoom(5, -1, -1, 0), Is.EqualTo(4.4f).Within(.0001));
            Assert.That(LegacyGameplayCameraInput.Zoom(5, 2, 0, .2f), Is.EqualTo(6.2f).Within(.0001));
            Assert.That(LegacyGameplayCameraInput.Zoom(5, 0, 1, 1f / 60), Is.EqualTo(5.06f).Within(.0001));
            Assert.That(LegacyGameplayCameraInput.Zoom(1, -1, 0, .02f), Is.EqualTo(1));
            Assert.That(LegacyGameplayCameraInput.Zoom(15, 1, 0, .02f), Is.EqualTo(15));
        }

        [Test]
        public void CameraAdaptsPixelMotionThroughTheOriginalMouseAxesAndSensitivity()
        {
            var look = LegacyGameplayCameraInput.Look(new Vector2(100, 50));
            Assert.That(look.x, Is.EqualTo(36).Within(.0001));
            Assert.That(look.y, Is.EqualTo(-9).Within(.0001));
            var configured = LegacyGameplayCameraInput.Look(new Vector2(100, 50), .5f, true);
            Assert.That(configured.x, Is.EqualTo(18).Within(.0001));
            Assert.That(configured.y, Is.EqualTo(4.5f).Within(.0001));
        }
    }
}
