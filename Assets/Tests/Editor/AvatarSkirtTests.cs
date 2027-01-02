using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Tests
{
    public sealed class AvatarSkirtTests
    {
        [TestCase(160, "run", .25f)]
        [TestCase(315, "stand1", 0f)]
        [TestCase(315, "run", .25f)]
        public void ProjectionUsesTheActualHemWithoutChangingTheLegMeshes(int pants, string motion, float phase)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || SystemInfo.graphicsShaderLevel < 45)
                Assert.Ignore("The skirt projection test requires a graphics device with structured buffers.");

            var root = new GameObject("Skirt projection") { layer = 30 };
            var camera = new GameObject("Garment camera").AddComponent<Camera>();
            var previous = RenderTexture.active;
            var target = new RenderTexture(512, 512, 24);
            var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            try
            {
                var catalog = new CreationCatalog();
                int Choice(string category) => (int)catalog.Choices(category, 2)[0]["value"];
                var character = CreationCatalog.Preview(new CharacterCreation
                {
                    Style = new CharacterStyle { Gender = 2, FaceStyle = Choice("face"), HairStyle = Choice("hair") },
                    UpperBodyId = Choice("shirt"), LowerBodyId = pants, FootId = Choice("shoes")
                });
                var avatar = root.AddComponent<NativeAvatarPreview>();
                avatar.Apply(character);
                Assert.True(avatar.IsReady, avatar.LastError);
                var animator = avatar.PlayerAnimation.Animator;
                animator.Play(motion, 0, phase);
                animator.Update(0);
                var pelvis = animator.GetComponentsInChildren<Transform>().First(t => t.name == "Bip01 Pelvis");
                var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>();
                var meshes = skins.Select(r => r.sharedMesh).ToArray();

                camera.enabled = false;
                camera.cullingMask = 1 << root.layer;
                camera.orthographic = true;
                camera.orthographicSize = .43f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.gray;
                camera.targetTexture = target;
                var center = pelvis.position + Vector3.down * .18f;
                camera.transform.position = center + pelvis.TransformDirection(new Vector3(0, -1, -.4f)) * 2;
                camera.transform.LookAt(center);
                Color32[] Capture(bool enabled)
                {
                    avatar.FixSkirt = enabled;
                    LifecycleTest.Invoke(avatar, "LateUpdate");
                    camera.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    Directory.CreateDirectory("Logs/SkirtReview");
                    File.WriteAllBytes($"Logs/SkirtReview/{pants}-{motion}-{enabled}.png", image.EncodeToPNG());
                    return image.GetPixels32();
                }

                var original = Capture(false);
                var corrected = Capture(true);
                var receivers = skins.Where(r => r.sharedMaterial.IsKeywordEnabled("FFONE_SKIRT_PROJECTION")).ToArray();
                Assert.That(receivers.Length, Is.EqualTo(pants == 315 ? 2 : 1));
                foreach (var renderer in receivers)
                {
                    Assert.False(renderer.bones.Any(b => b.name.StartsWith("Bip01 Skirt ")));
                    Assert.That(renderer.sharedMaterial.GetVector("_SkirtRange").y, Is.InRange(.05f, .32f));
                }
                CollectionAssert.AreEqual(meshes, skins.Select(r => r.sharedMesh));
                int changes = original.Zip(corrected, (a, b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b))
                    .Count(delta => delta > 10);
                if (motion == "stand1") Assert.Zero(changes, "Stockings must stay unchanged when no leg crosses the fabric.");
                if (motion == "run")
                {
                    Assert.Greater(changes, 30, "The running pose exposes the thigh through the back panel.");
                    // This camera frames the bent shin and stockings in the lower left.
                    for (int y = 185; y < 246; y++)
                        for (int x = 200; x < 226; x++)
                            Assert.AreEqual(original[y * target.width + x], corrected[y * target.width + x], "Shin outside the hem");
                }
                LifecycleTest.Invoke(avatar, "OnDisable");
                Assert.False(receivers.Any(r => r.sharedMaterial.IsKeywordEnabled("FFONE_SKIRT_PROJECTION")));
                LifecycleTest.Invoke(avatar, "LateUpdate");
                Assert.True(receivers.All(r => r.sharedMaterial.IsKeywordEnabled("FFONE_SKIRT_PROJECTION")));
                avatar.FixSkirt = false;
                LifecycleTest.Invoke(avatar, "LateUpdate");
                Assert.False(receivers.Any(r => r.sharedMaterial.IsKeywordEnabled("FFONE_SKIRT_PROJECTION")));
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(image);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(root);
            }
        }
    }
}
