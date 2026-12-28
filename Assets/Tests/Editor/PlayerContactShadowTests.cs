using System.Collections;
using FFOne.Characters;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class PlayerContactShadowTests
    {
        [UnityTest]
        public IEnumerator ContactShadowDarkensTheGroundAroundTheBootsAndStaysOnTheFloorWhenJumping()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var floor = new GameObject("Ground").AddComponent<BoxCollider>();
            floor.center = Vector3.down * .5f;
            floor.size = new Vector3(4, 1, 4);
            var player = new GameObject("Player");
            NativePlayerMotor.Configure(player.AddComponent<CharacterController>());
            player.AddComponent<PlayerContactShadow>();
            var view = new GameObject("Shadow camera").AddComponent<Camera>();
            view.transform.SetPositionAndRotation(Vector3.up * 3, Quaternion.Euler(90, 0, 0));
            view.orthographic = true;
            view.orthographicSize = 1;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = Color.white;
            var target = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            view.targetTexture = target;
            var previous = RenderTexture.active;
            var image = new Texture2D(64, 64, TextureFormat.RGBA32, false, true);
            try
            {
                Physics.SyncTransforms();
                yield return null;
                yield return null;
                var mark = player.GetComponentInChildren<MeshRenderer>();
                Assert.That(mark && mark.enabled, Is.True);
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                {
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
                    RenderTexture.active = previous;
                    // Measure transmitted light at the centre, beside a boot and outside the footprint.
                    Assert.That(image.GetPixel(32, 32).r, Is.InRange(.2f, .5f));
                    Assert.That(image.GetPixel(44, 32).r, Is.InRange(.5f, .8f));
                    Assert.That(image.GetPixel(54, 32).r, Is.GreaterThan(.95f));
                }
                player.transform.position += Vector3.up * 1.5f;
                yield return null;
                Assert.That(mark.enabled, Is.True);
                Assert.That(mark.transform.position.y, Is.InRange(0, .05f));
            }
            finally
            {
                RenderTexture.active = previous;
                view.targetTexture = null;
                Object.Destroy(target);
                Object.Destroy(image);
                Object.Destroy(view.gameObject);
                Object.Destroy(player);
                Object.Destroy(floor.gameObject);
            }
            yield return new ExitPlayMode();
        }
    }
}
