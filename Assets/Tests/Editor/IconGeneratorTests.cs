using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class IconGeneratorTests
    {
        [Test]
        public void NanoDirectoryUsesCanonicalPrefabsOnly()
        {
            var paths = IconGenerator.NanoPaths();
            Assert.That(paths, Does.Contain("Assets/Characters/Nanos/Dexter/Prefabs/Dexter.prefab"));
            Assert.That(paths, Does.Contain("Assets/Characters/Nanos/Eddy/Prefabs/Eddy.prefab"));
            Assert.That(paths, Has.None.Contains("_LegacyImport"));
            Assert.That(IconFrame.Default(false).Outline, Is.Zero);
            Assert.That(IconFrame.Default(true).Outline, Is.Positive);
        }

        [Test]
        public void OutlineExpandsCoverageWithoutPaintingTheCanvas()
        {
            var pixels = new Color32[128 * 128];
            const int center = 64 * 128 + 64;
            pixels[center] = Color.white;
            IconGenerator.Outline(pixels, 2, Color.black);
            Assert.That(pixels[center], Is.EqualTo((Color32)Color.white));
            Assert.That(pixels[center - 1], Is.EqualTo((Color32)Color.black));
            Assert.That(pixels[center + 2 * 128].a, Is.Positive);
            Assert.That(pixels[center + 3].a, Is.Zero);
            Assert.That(pixels[0].a, Is.Zero);
        }

        [Test]
        public void EquipmentModelAndPrefabShareUnambiguousVariantNames()
        {
            const string root = "Assets/Characters/Player/Equipment/Tops/shirt_prince/";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(root + "Models/m_shirt_prince.glb");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(root + "Prefabs/m_shirt_prince.prefab");
            Assert.That(source, Is.Not.Null);
            Assert.That(prefab, Is.Not.Null);
            Assert.That(IconEquipment.Resolve(source), Is.EqualTo(prefab));
            var catalog = new IconEquipment();
            var variants = catalog.For(source);
            Assert.That(variants, Is.EqualTo(catalog.For(prefab)));
            var sameItem = variants.Where(v => v.Primary.EndsWith("/m_shirt_prince_a.png")).ToArray();
            Assert.That(sameItem.Select(v => v.Skin).Distinct().Count(), Is.EqualTo(2));
            Assert.That(sameItem.Select(v => v.Caption), Is.Unique);
        }

        [Test]
        public void EquipmentPrefabUsesTheSameTransparentCanvas()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("A graphics device is required to exercise the URP renderer.");
            const string source = "Assets/Characters/Player/Equipment/Weapons/Thrown/throw_appleofdiscord/Prefabs/throw_appleofdiscord.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(source);
            Assert.That(prefab, Is.Not.Null);
            Assert.That(IconGenerator.IsNano(prefab), Is.False);
            var material = prefab.GetComponentInChildren<Renderer>(true).sharedMaterial;
            var original = material.GetTexture("_MainTex");
            var variants = new IconEquipment().For(prefab);
            Assert.That(variants.Select(v => v.Primary), Has.Member("characters/player/items/weapon/throw_appleofdiscord/textures/appleofdiscord.png"));
            var pewter = variants.Single(v => v.Primary.EndsWith("/appleofdiscord_a.png"));
            var frame = IconFrame.Default(false);
            frame.Yaw = 28;
            frame.Pitch = 12;
            var icon = IconGenerator.Render(prefab, frame);
            Texture2D alternate = null;
            try
            {
                Directory.CreateDirectory("Logs/ContentEditors");
                File.WriteAllBytes("Logs/ContentEditors/equipment-icon.png", icon.EncodeToPNG());
                Assert.That(icon.width, Is.EqualTo(128));
                Assert.That(icon.height, Is.EqualTo(128));
                var pixels = icon.GetPixels32();
                Assert.That(pixels.Count(p => p.a == 0), Is.GreaterThan(500));
                Assert.That(pixels.Count(p => p.a == 255), Is.GreaterThan(500));
                Assert.That(pixels.Count(p => p.a == 255 && p.r - p.b > 45 && p.g - p.b > 30),
                    Is.GreaterThan(500), "The default apple must be gold, not a blank material.");
                alternate = IconGenerator.Render(prefab, frame, pewter);
                File.WriteAllBytes("Logs/ContentEditors/equipment-variant.png", alternate.EncodeToPNG());
                var grey = alternate.GetPixels32();
                Assert.That(grey.Count(p => p.a == 255 && p.r - p.b > 45 && p.g - p.b > 30), Is.LessThan(100));
                Assert.That(grey.Count(p => p.a == 255 && p.r < 225), Is.GreaterThan(500));
                Assert.That(material.GetTexture("_MainTex"), Is.EqualTo(original));
                Assert.That(ContentLayoutSetup.ArtworkAddress("Assets/UI/Icons/generated/throw_appleofdiscord.png"),
                    Is.EqualTo("icons/generated/throw_appleofdiscord"));
            }
            finally
            {
                Object.DestroyImmediate(icon);
                if (alternate) Object.DestroyImmediate(alternate);
            }
        }

        [Test]
        public void ConstructorDraftRendersWithoutSavingAnAppearanceOrPrefab()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("A graphics device is required to exercise the URP renderer.");
            var document = AssetDatabase.LoadAssetAtPath<NativeDataDocument>("Assets/Data/Tables/data/hnpc/catalog.asset");
            var draft = document.ToToken()["appearances"].First(a => (int)a["index"] == 1).DeepClone();
            draft["index"] = 99999;
            var image = IconGenerator.Render(null, IconFrame.Default(false), null, draft);
            try
            {
                Assert.AreEqual("HNPC_99999", image.name);
                var pixels = image.GetPixels32();
                Assert.That(pixels.Count(p => p.a == 0), Is.GreaterThan(500));
                Assert.That(pixels.Count(p => p.a == 255), Is.GreaterThan(500));
                Directory.CreateDirectory("Logs/ContentEditors");
                File.WriteAllBytes("Logs/ContentEditors/hnpc-icon.png", image.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(image); }
        }

        [Test]
        public void RenderNanoAndRoundTripTransparentPng()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("A graphics device is required to exercise the URP renderer.");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Characters/Nanos/Dexter/Prefabs/Dexter.prefab");
            Assert.That(IconGenerator.IsNano(prefab), Is.True);
            var previous = RenderTexture.active;
            int scenes = EditorSceneManager.previewSceneCount;
            Texture2D plain = null, outlined = null;
            var decoded = new Texture2D(2, 2);
            try
            {
                plain = IconGenerator.Render(prefab, IconFrame.Default(false));
                outlined = IconGenerator.Render(prefab, IconFrame.Default(true));
                byte[] png = outlined.EncodeToPNG();
                Directory.CreateDirectory("Logs/ContentEditors");
                File.WriteAllBytes("Logs/ContentEditors/nano-plain.png", plain.EncodeToPNG());
                File.WriteAllBytes("Logs/ContentEditors/nano-outlined.png", png);
                Assert.That(decoded.LoadImage(png), Is.True);
                Assert.That(decoded.width, Is.EqualTo(128));
                Assert.That(decoded.height, Is.EqualTo(128));
                var pixels = decoded.GetPixels32();
                Assert.That(pixels.Count(p => p.a == 255), Is.GreaterThan(500));
                Assert.That(pixels.Count(p => p.a > 0 && p.a < 255), Is.GreaterThan(30));
                Assert.That(pixels.Count(p => p.a > 0), Is.GreaterThan(plain.GetPixels32().Count(p => p.a > 0)));
                for (int i = 0; i < pixels.Length; ++i)
                    if (i % 128 is 0 or 127 || i / 128 is 0 or 127)
                        Assert.That(pixels[i].a, Is.Zero, "A transparent margin must surround the entire icon.");
                Assert.That(RenderTexture.active, Is.SameAs(previous));
                Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(scenes));
            }
            finally
            {
                if (plain) Object.DestroyImmediate(plain);
                if (outlined) Object.DestroyImmediate(outlined);
                Object.DestroyImmediate(decoded);
            }
        }
    }
}
