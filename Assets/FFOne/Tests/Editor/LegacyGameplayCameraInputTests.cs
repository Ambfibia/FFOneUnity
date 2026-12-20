using FFOne.UI;
using FFOne.World;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class LegacyGameplayCameraInputTests
    {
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
