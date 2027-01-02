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
            var shadow = player.AddComponent<PlayerContactShadow>();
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
            GameObject overlay = null;
            Material grass = null;
            void ReadFrame()
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
                RenderTexture.active = previous;
            }
            try
            {
                Physics.SyncTransforms();
                yield return null;
                yield return null;
                var mark = player.GetComponentInChildren<MeshRenderer>();
                Assert.That(mark && mark.enabled, Is.True);
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                {
                    ReadFrame();
                    // Measure transmitted light at the centre, beside a boot and outside the footprint.
                    Assert.That(image.GetPixel(32, 32).r, Is.InRange(.2f, .5f));
                    Assert.That(image.GetPixel(44, 32).r, Is.InRange(.5f, .8f));
                    Assert.That(image.GetPixel(54, 32).r, Is.GreaterThan(.95f));

                    // A white copy isolates depth and render order from the grass texture.
                    grass = new Material(UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(
                        "Assets/Environment/Buildings/Residential/TreeHouse_SBKN/Materials/TreeHouse_SBKN_PlantTile.mat"));
                    grass.mainTexture = Texture2D.whiteTexture;
                    grass.SetVector("_Emission", Vector4.one);
                    overlay = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    overlay.GetComponent<Collider>().enabled = false;
                    overlay.GetComponent<MeshRenderer>().sharedMaterial = grass;
                    overlay.transform.SetPositionAndRotation(Vector3.up * .0531f, Quaternion.Euler(90, 0, 0));
                    overlay.transform.localScale = Vector3.one * 2;
                    yield return null;
                    ReadFrame();
                    Assert.That(image.GetPixel(32, 32).r, Is.InRange(.2f, .5f), "Treehouse grass receives the shadow.");
                    overlay.transform.position = Vector3.up * .2f;
                    yield return null;
                    ReadFrame();
                    Assert.That(image.GetPixel(32, 32).r, Is.GreaterThan(.95f), "A raised surface still occludes the shadow.");
                }
                player.transform.position += Vector3.up * 1.5f;
                yield return null;
                Assert.That(mark.enabled, Is.True);
                Assert.That(mark.transform.position.y, Is.InRange(0, .05f));

                var mesh = mark.GetComponent<MeshFilter>().sharedMesh;
                var material = mark.sharedMaterial;
                var second = floor.gameObject.AddComponent<PlayerContactShadow>();
                yield return null;
                Object.Destroy(shadow);
                yield return null;
                yield return null;
                Assert.False(mark, "Removing just the component must remove its shadow surface.");
                Assert.True(mesh && material, "Another shadow still owns the shared plane.");
                Object.Destroy(second);
                yield return null;
                yield return null;
                Assert.False(mesh);
                Assert.False(material);
            }
            finally
            {
                RenderTexture.active = previous;
                view.targetTexture = null;
                Object.Destroy(target);
                Object.Destroy(image);
                if (overlay) Object.Destroy(overlay);
                if (grass) Object.Destroy(grass);
                Object.Destroy(view.gameObject);
                Object.Destroy(player);
                Object.Destroy(floor.gameObject);
            }
            yield return new ExitPlayMode();
        }
    }
}
