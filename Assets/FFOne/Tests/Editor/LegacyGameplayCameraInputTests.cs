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
