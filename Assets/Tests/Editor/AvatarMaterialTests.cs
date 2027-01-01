using System.Linq;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.Tests
{
    public sealed class AvatarMaterialTests
    {
        [TestCase(1, true)]
        [TestCase(2, false)]
        public void WaistPriorityFollowsTheRigAndClearsWhenUndressed(int gender, bool preview)
        {
            var catalog = new CreationCatalog();
            int Choice(string category) => (int)catalog.Choices(category, gender)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation {
                Style = new CharacterStyle { Gender = gender, FaceStyle = Choice("face"), HairStyle = Choice("hair") },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
            });
            var root = new GameObject("Garment layers");
            try
            {
                var avatar = root.AddComponent<NativeAvatarPreview>();
                avatar.Apply(character, preview);
                Assert.That(avatar.IsReady, Is.True, avatar.LastError);
                Material[] Materials() => root.GetComponentsInChildren<SkinnedMeshRenderer>()
                    .SelectMany(renderer => renderer.sharedMaterials).Where(m => m.HasProperty("_GarmentWaist")).ToArray();
                var materials = Materials();
                var top = materials.First(m => m.GetVector("_GarmentWaist").w > 0);
                var pants = materials.First(m => m.GetVector("_GarmentWaist").w < 0);
                Assert.That(top.renderQueue, Is.LessThan(pants.renderQueue));
                var original = top.GetVector("_GarmentWaist");
                root.transform.position += Vector3.right;
                avatar.FinishPose();
                Assert.That(top.GetVector("_GarmentWaist").x, Is.EqualTo(original.x + 1).Within(.0001f));
                Assert.That(pants.GetVector("_GarmentWaist").x, Is.EqualTo(original.x + 1).Within(.0001f));

                character.Equipment[1] = new EquipmentItem();
                avatar.Apply(character, preview);
                Assert.That(avatar.LastError, Is.Null);
                Assert.That(Materials(), Does.Contain(pants), "Removing the shirt should retain the pants material.");
                Assert.That(Materials().All(m => m.GetVector("_GarmentWaist") == Vector4.zero), Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void CombinedWeaponChangesOnlyTheWeaponAndPreservesBodyMaterials()
        {
            var root = new GameObject("Equipment slot replacement");
            try
            {
                var avatar = root.AddComponent<NativeAvatarPreview>();
                var character = new Network.CharacterInfo();
                character.Equipment[6] = new EquipmentItem { ItemType = 6, ItemId = 174 };
                avatar.Apply(character);
                Assert.That(avatar.IsReady, Is.True, avatar.LastError);
                var animator = avatar.PlayerAnimation.Animator;
                var parts = avatar.DisplayedParts.ToArray();
                Material[] Materials() => parts.SelectMany(part => part.GetComponentsInChildren<Renderer>(true))
                    .SelectMany(renderer => renderer.sharedMaterials).ToArray();
                var materials = Materials();

                void ApplyWeapon(EquipmentItem weapon)
                {
                    character.Equipment[0] = weapon;
                    avatar.Apply(character);
                    Assert.That(avatar.LastError, Is.Null);
                    Assert.AreSame(animator, avatar.PlayerAnimation.Animator);
                    CollectionAssert.AreEqual(parts, avatar.DisplayedParts.Where(part => part != avatar.WeaponModel));
                    CollectionAssert.AreEqual(materials, Materials());
                }

                var item = new EquipmentItem { ItemId = 679 };
                ApplyWeapon(item);
                var sword = avatar.WeaponModel;
                Assert.That(sword, Is.Not.Null);
                item.Option = 758 << 16;
                ApplyWeapon(item);
                var pistol = avatar.WeaponModel;
                Assert.That(sword == null, Is.True, "The old weapon should be released in EditMode.");
                Assert.That(pistol.GetComponentsInChildren<Renderer>().SelectMany(r => r.sharedMaterials)
                    .Any(m => m.mainTexture && m.mainTexture.name == "pistolhat_musketpropeller"), Is.True);
                item.Option |= 1;
                item.TimeLimit = 120;
                ApplyWeapon(item);
                Assert.AreSame(pistol, avatar.WeaponModel);
                ApplyWeapon(default);
                Assert.That(pistol == null, Is.True);
                Assert.That(avatar.WeaponModel, Is.Null);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ShirtCoversAProtrudingWaistbandWithoutHidingOtherFabric()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var top = new Material(Shader.Find("FFOne/NativeToon"));
            var pants = new Material(top);
            var transparent = Ramp(Color.clear);
            try
            {
                foreach (var m in new[] { top, pants })
                {
                    m.SetFloat("_Cull", 0);
                    m.SetFloat("_Comic", 0);
                    m.SetFloat("_Toon", 0);
                    m.SetVector("_Color", Vector4.zero);
                    m.SetColor("_Emission", m == top ? Color.red : Color.green);
                }
                Color Sample(float height)
                {
                    top.SetVector("_GarmentWaist", new Vector4(0, height, -1, 1));
                    pants.SetVector("_GarmentWaist", new Vector4(0, height, -1, -1));
                    return RenderSurface(top, pants: pants);
                }
                Assert.That(Sample(0).r, Is.GreaterThan(.5f), "The waistband protrudes five centimetres.");
                Assert.That(Sample(.6f).g, Is.GreaterThan(.5f), "Keep normal depth testing away from the seam.");
                top.mainTexture = transparent;
                Assert.That(Sample(0).g, Is.GreaterThan(.5f), "A transparent texel cannot hide the waistband.");
            }
            finally
            {
                Object.DestroyImmediate(top);
                Object.DestroyImmediate(pants);
                Object.DestroyImmediate(transparent);
            }
        }

        [Test]
        public void UnavailableVariantOnlyClearsItsOwnVisualSlot()
        {
            var missing = new JObject { ["modelStatus"] = "missing" };
            var ambiguous = new JObject { ["modelStatus"] = "ambiguous" };
            Assert.That(NativeAvatarPreview.UsesBaseApparel("shirt", 822, missing), Is.True);
            Assert.That(NativeAvatarPreview.UsesBaseApparel("shirt", 822, ambiguous), Is.False);
            Assert.That(NativeAvatarPreview.UsesBaseApparel("pants", 1, missing), Is.True);
            Assert.That(NativeAvatarPreview.UsesBaseApparel("shoes", 0, null), Is.True);
            Assert.That(NativeAvatarPreview.UsesBaseApparel("face", 1, missing), Is.False);
            Assert.That(NativeAvatarPreview.UsesBaseApparel("shirt", 822, null), Is.False);
            Assert.That(NativeAvatarPreview.UnavailableAppearance(JValue.CreateNull()), Is.False);
            Assert.That(NativeAvatarPreview.UnavailableAppearance(new JObject { ["modelStatus"] = "verified_unique" }), Is.False);
        }

        [Test]
        public void RestoredEquipmentKeepsDifferentVariantsAndShaderInputs()
        {
            const string path = "Assets/Data/Tables/data/character_creation/avatar_items.asset";
            var items = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(path).ToToken()["items"]
                .ToDictionary(row => ((string)row["category"], (int)row["itemNumber"]));
            string Route(string slot, int id, string gender) =>
                (string)items[(slot, id)][gender]["models"].Single()["exactRoute"];
            foreach (var gender in new[] { "male", "female" })
            {
                Assert.That(NativeAvatarPreview.UsesBaseApparel("shirt", 822, items[("shirt", 822)][gender]), Is.True);
                Assert.That(Route("weapon", 679, gender), Is.EqualTo("wear/sword_of_billy.nif"));
                Assert.That(Route("weapon", 681, gender), Is.EqualTo("wear/anchor.nif"));
                Assert.That(Route("weapon", 782, gender), Is.EqualTo("wear/glove_smackhand.nif"));
                Assert.That(Route("weapon", 758, gender), Is.EqualTo("wear/pistol_musket.nif"));
                Assert.That(Route("back", 174, gender), Is.EqualTo("wear/back_mercenaryjetpack.nif"));
                Assert.That(Route("back", 1, gender), Is.EqualTo("wear/back_angelswing.nif"));
                foreach (var id in new[] { 3, 66, 76, 100, 115 })
                    Assert.That(Route("back", id, gender), Is.EqualTo("wear/back_angelwing.nif"));
                foreach (var id in new[] { 758, 759, 760, 761, 762 })
                    Assert.That(items[("weapon", id)][gender]["primaryTexture"]["candidates"].Count(), Is.EqualTo(1));
            }
            foreach (var slot in new[] { "pants", "shoes" })
            {
                // The cached wearable table uses this exact Academy mesh for both rigs.
                Assert.That(Route(slot, 653, "male"), Is.EqualTo($"wear/m_{slot}_treasurehunter.nif"));
                Assert.That(Route(slot, 653, "female"), Is.EqualTo(Route(slot, 653, "male")));
                Assert.That(NativeAvatarPreview.UsesBaseApparel(slot, 653, items[(slot, 653)]["female"]), Is.False);
            }
        }

        [Test]
        public void SharedPlaceholderIconsResolveToFiveDifferentWearables()
        {
            var items = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(
                "Assets/Data/Tables/data/character_creation/avatar_items.asset").ToToken()["items"]
                .ToDictionary(row => ((string)row["category"], (int)row["itemNumber"]));
            var catalog = AssetDatabase.LoadAssetAtPath<NativeContentCatalog>("Assets/Data/Catalogs/NativeContent.asset");
            foreach (var (slot, id, number) in new[] { ("hat", 354, 2316), ("hat", 355, 2445),
                         ("shirt", 655, 2355), ("shirt", 662, 2388), ("shirt", 663, 2389) })
            {
                var icon = items[(slot, id)]["icon"];
                Assert.That((int)icon["iconNumber"], Is.EqualTo(number));
                var image = icon["candidates"].Single();
                string address = "icons/items/cosmetics/cosicon_" + number;
                Assert.That((string)image["path"], Is.EqualTo(address + ".png"));
                Assert.That(catalog.Find(address + ".png")?.Resource, Is.EqualTo(address));
                var path = "Assets/UI/Icons/items/cosmetics/cosicon_" + number + ".png";
                Assert.That(AssetDatabase.GetAssetPath(ContentAssets.Load<Texture2D>(address)), Is.EqualTo(path));
                var pixels = new Texture2D(2, 2);
                try
                {
                    Assert.That(pixels.LoadImage(System.IO.File.ReadAllBytes(path)), Is.True);
                    Assert.That(pixels.GetPixels32().Where(p => p.a > 128).Distinct().Count(), Is.GreaterThan(64));
                }
                finally { Object.DestroyImmediate(pixels); }
            }
        }

        [Test]
        public void AuthoredToonRampChangesRenderedPaletteWhileComicStyleKeepsItsPalette()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var shader = Shader.Find("FFOne/NativeToon");
            Assert.That(shader, Is.Not.Null);
            var material = new Material(shader);
            var redRamp = Ramp(new Color(.8f, .1f, .1f, 1));
            var greenRamp = Ramp(new Color(.1f, .8f, .1f, 1));
            try
            {
                material.SetTexture("_MainTex", Texture2D.whiteTexture);
                material.SetColor("_Color", new Color(.5f, .5f, .5f, 1));
                material.SetFloat("_Toon", 1);
                material.SetFloat("_RimIntensity", 0);
                material.SetFloat("_Outline", 0);
                material.SetFloat("_Cull", 0);
                NativeAvatarMaterials.Configure(material, "shirt");
                material.SetTexture("_ShaderMap", redRamp);
                var red = RenderSurface(material);
                material.SetTexture("_ShaderMap", greenRamp);
                var green = RenderSurface(material);
                Assert.That(red.r, Is.GreaterThan(.2f), "The surface must render into the target.");
                Assert.That(green.g, Is.GreaterThan(.2f));
                Assert.That(red.r, Is.GreaterThan(red.g * 4), "Source toon shading must sample ramp RGB.");
                Assert.That(green.g, Is.GreaterThan(green.r * 4));

                material.SetFloat("_Comic", 1);
                material.SetTexture("_ShaderMap", redRamp);
                var comicRed = RenderSurface(material);
                material.SetTexture("_ShaderMap", greenRamp);
                var comicGreen = RenderSurface(material);
                Assert.That(Vector3.Distance(Rgb(comicRed), Rgb(comicGreen)), Is.LessThan(.02f),
                    "The separate comic style keeps its native palette.");
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(redRamp);
                Object.DestroyImmediate(greenRamp);
            }
        }

        [TestCase("m")]
        [TestCase("f")]
        public void FaceDecalDrawsAfterSkinWithoutChangingAuthoredBlendOrDepth(string gender)
        {
            string face = gender + "_face_001_type01";
            var prefab = NativeModelAssets.Load($"characters/player/items/mask/{face}/models/{face}/model.glb");
            Assert.That(prefab, Is.Not.Null);
            var source = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .SelectMany(renderer => renderer.sharedMaterials).Distinct().ToArray();
            Assert.That(source.All(material => material.shader.name == "FFOne/NativeToon"), Is.True);
            Assert.That(source.Length, Is.EqualTo(2));
            var queues = source.Select(material => material.renderQueue).ToArray();
            var copies = source.Select(m => new Material(m)).ToArray();
            try
            {
                for (int i = 0; i < copies.Length; i++)
                {
                    NativeAvatarMaterials.Configure(copies[i], "face");
                    foreach (string property in new[] { "_SrcBlend", "_DstBlend", "_ZWrite", "_Cull", "_Toon" })
                        Assert.That(copies[i].GetFloat(property), Is.EqualTo(source[i].GetFloat(property)), property);
                    Assert.That(copies[i].GetColor("_Color"), Is.EqualTo(source[i].GetColor("_Color")));
                    Assert.That(copies[i].GetTexture("_ShaderMap"), Is.EqualTo(source[i].GetTexture("_ShaderMap")));
                    Assert.That(source[i].renderQueue, Is.EqualTo(queues[i]), "Shared imported material stays intact.");
                }
                var skin = copies.Single(m => m.name.Contains("sub"));
                var decal = copies.Single(m => m.name.Contains("main"));
                Assert.That(skin.renderQueue, Is.LessThan(decal.renderQueue),
                    "Separate renderer bounds must not choose the face layer order.");
                Assert.That((ColorWriteMask)skin.GetFloat("_ColorMask"), Is.EqualTo(ColorWriteMask.All));
                Assert.That((ColorWriteMask)decal.GetFloat("_ColorMask"),
                    Is.EqualTo(ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue));
            }
            finally
            {
                foreach (var material in copies) Object.DestroyImmediate(material);
            }
        }

        [TestCase(1, 108, 80, 89, 101)]
        [TestCase(2, 70, 91, 116, 130)]
        public void BlinkRetainsTheOriginalBrowAndOnlyShowsClosedLids(int appearance, int browX, int browY, int lashY, int lidY)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var root = new GameObject("Face decal render");
            try
            {
                var avatar = root.AddComponent<NativeAvatarPreview>();
                avatar.ApplyHnpc(appearance);
                Assert.That(avatar.IsReady, Is.True, avatar.LastError);
                var decal = root.GetComponentsInChildren<SkinnedMeshRenderer>()
                    .SelectMany(renderer => renderer.sharedMaterials)
                    .Single(m => m.name.Contains("_face_") && m.renderQueue == 2901);
                // Sample decal coverage directly, before compositing onto skin.
                decal.SetFloat("_Cull", 0);
                decal.SetFloat("_ColorMask", (float)ColorWriteMask.All);
                decal.SetFloat("_SrcBlend", (float)BlendMode.One);
                decal.SetFloat("_DstBlend", (float)BlendMode.Zero);
                decal.mainTextureScale = Vector2.zero;
                float Coverage(int x, int y)
                {
                    decal.mainTextureOffset = new Vector2(x + .5f, 255.5f - y) / 256;
                    return RenderSurface(decal).a;
                }
                float brow = Coverage(browX, browY);
                Assert.That(brow, Is.GreaterThan(.7f));
                Assert.That(Coverage(65, lashY), Is.GreaterThan(.7f));
                avatar.TickBlink(32);
                Assert.That(Coverage(browX, browY), Is.EqualTo(brow).Within(.01f));
                Assert.That(Coverage(65, lashY), Is.LessThan(.1f));
                Assert.That(Coverage(65, lidY), Is.GreaterThan(.7f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void FusionMaskScrollsHalfATileInTwoSeconds()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find("FFOne/NativeToon"));
            var mask = new Texture2D(1, 4, TextureFormat.RGBA32, false, true)
                { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point };
            try
            {
                // The middle half of the red channel is solid Fusion Matter.
                // Sampling at the centre makes both UV origins equivalent.
                mask.SetPixels(new[] { Color.black, Color.red, Color.red, Color.black });
                mask.Apply();
                material.mainTexture = mask;
                material.SetFloat("_FusionMatter", 1);
                material.SetFloat("_Comic", 0);
                material.SetFloat("_Toon", 0);
                material.SetFloat("_Cull", 0);
                Assert.That(RenderSurface(material, seconds: 0).g, Is.GreaterThan(.5f));
                Assert.That(RenderSurface(material, seconds: 2).g, Is.LessThan(.01f));
                Assert.That(RenderSurface(material, seconds: 4).g, Is.GreaterThan(.5f));
            }
            finally
            {
                Object.DestroyImmediate(mask);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void AdditiveBlackTexelsStayDarkInDistrictFog()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find("FFOne/NativeToon"));
            try
            {
                material.SetFloat("_Comic", 0);
                material.SetFloat("_Toon", 0);
                material.SetFloat("_Cull", 0);
                material.SetFloat("_DstBlend", (float)BlendMode.One);
                var fog = new Vector4(0, 1, 0, 4);
                material.mainTexture = Texture2D.whiteTexture;
                Assert.That(RenderSurface(material, fog: fog).r, Is.GreaterThan(.2f));
                material.mainTexture = Texture2D.blackTexture;
                Assert.That(RenderSurface(material, fog: fog).g, Is.LessThan(.01f));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void BarrierKeepsBrightnessAcrossACornerAndIntoTheDistance()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find("FFOne/InfectedZoneBarrier"));
            try
            {
                material.SetVector("_Span", new Vector4(12, 3, 0, 0));
                // Sample the same interior texel from either side of a corner.
                float near = RenderSurface(material, 2.5f, new Vector3(0, 0, 4)).g;
                float far = RenderSurface(material, 2.5f, new Vector3(0, 0, 64)).g;
                float grazing = RenderSurface(material, 2.5f, new Vector3(65, 0, -1)).g;
                Assert.That(near, Is.GreaterThan(.025f));
                Assert.That(far, Is.EqualTo(near).Within(.015f));
                Assert.That(grazing, Is.EqualTo(far).Within(.005f));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void BarrierUsesTheSameExpandingRingAcrossAJoinAndLoopsAfterSixSeconds()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            const string path = "Assets/Environment/Effects/InfectedZoneBarrier/Materials/InfectedZoneBarrier.mat";
            var material = new Material(AssetDatabase.LoadAssetAtPath<Material>(path));
            try
            {
                // The middle ring is at 35.5/64 of its radius. One second into
                // Plane08 the wave has expanded to half the generator's reach.
                var emitter = new Vector4(-8.35f, 0, -1, 30);
                var camera = new Vector3(0, 0, 4);
                material.SetVector("_Emitter", emitter);
                var before = RenderSurface(material, .5f, camera);
                var crest = RenderSurface(material, 1, camera);
                Assert.That(crest.g, Is.GreaterThan(before.g + .05f));
                Assert.That(crest.b, Is.GreaterThan(crest.g));
                Assert.That(crest.r, Is.LessThan(.02f));
                var far = RenderSurface(material, 1, new Vector3(65, 0, -1));
                Assert.That(far.g, Is.EqualTo(crest.g).Within(.015f));
                Assert.That(RenderSurface(material, 7, camera).g, Is.EqualTo(crest.g).Within(.005f));

                material.SetVector("_Emitter", new Vector4(40, 0, -1, 30));
                material.SetVector("_LeftEmitter", emitter);
                Assert.That(RenderSurface(material, 1, camera).g, Is.EqualTo(crest.g).Within(.005f));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [TestCase("FFOne/WorldParticle")]
        [TestCase("FFOne/NativeToon")]
        public void HologramsSurviveBackgroundFoliageAndRespectForegroundDepth(string shader)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find(shader));
            var red = Ramp(Color.red);
            try
            {
                Assert.That(material.shader.FindPassTagValue(1, new ShaderTagId("LightMode")).name,
                    Is.EqualTo("FFCharacterOutline"));
                material.mainTexture = red;
                material.SetFloat("_Cull", 0);
                material.SetFloat("_ZWrite", 0);
                material.SetFloat("_SrcBlend", (int)BlendMode.One);
                material.SetFloat("_DstBlend", (int)BlendMode.One);
                material.SetFloat("_FFLateGlow", 1);
                if (shader == "FFOne/NativeToon")
                {
                    material.SetFloat("_OutlineCull", 0);
                    material.SetFloat("_Comic", 0);
                    material.SetFloat("_Toon", 0);
                }
                else material.SetVector("_TintColor", Vector4.one);

                Assert.That(RenderSurface(material).r, Is.LessThan(.01f), "Do not add the glow twice.");
                var behind = RenderSurface(material, foliageDepth: 2);
                Assert.That(behind.g, Is.GreaterThan(.5f));
                Assert.That(behind.r, Is.GreaterThan(.5f), "A distant leaf must not erase the hologram.");
                var inFront = RenderSurface(material, foliageDepth: .5f);
                Assert.That(inFront.g, Is.GreaterThan(.5f));
                Assert.That(inFront.r, Is.LessThan(.01f), "Opaque foreground leaves still write depth.");
            }
            finally
            {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void WorldToonAffectsSolidObjectsIndependentlyOfTerrainAndGlow()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find("FFOne/NativeWorld"));
            float objects = Shader.GetGlobalFloat("_FFOneToonObjects");
            float terrain = Shader.GetGlobalFloat("_FFOneToonGround");
            float cel = Shader.GetGlobalFloat("_FFOneCelShading");
            try
            {
                material.SetFloat("_Cull", 0);
                Shader.SetGlobalFloat("_FFOneCelShading", 0);
                Shader.SetGlobalFloat("_FFOneToonObjects", 0);
                Shader.SetGlobalFloat("_FFOneToonGround", 0);
                var original = RenderSurface(material);
                Shader.SetGlobalFloat("_FFOneToonGround", 1);
                Assert.That(RenderSurface(material), Is.EqualTo(original));
                Shader.SetGlobalFloat("_FFOneToonObjects", 1);
                var lit = RenderSurface(material);
                Assert.That(lit.r, Is.GreaterThan(original.r + .1f));
                Assert.That(lit.a, Is.EqualTo(original.a));
                material.SetFloat("_DstBlend", (int)BlendMode.One);
                Assert.That(RenderSurface(material), Is.EqualTo(original));
            }
            finally
            {
                Shader.SetGlobalFloat("_FFOneToonObjects", objects);
                Shader.SetGlobalFloat("_FFOneToonGround", terrain);
                Shader.SetGlobalFloat("_FFOneCelShading", cel);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void WorldCelHasTwoLightLevelsAndKeepsGlowAndAlpha()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find("FFOne/NativeWorld"));
            var paint = Ramp(new Color(.54f, .34f, .19f, .75f));
            float objects = Shader.GetGlobalFloat("_FFOneToonObjects");
            float cel = Shader.GetGlobalFloat("_FFOneCelShading");
            try
            {
                material.SetFloat("_Cull", 0);
                material.SetTexture("_MainTex", paint);
                Shader.SetGlobalFloat("_FFOneToonObjects", 0);
                Shader.SetGlobalFloat("_FFOneCelShading", 0);
                var original = RenderSurface(material);
                Shader.SetGlobalFloat("_FFOneCelShading", 1);
                var light = RenderSurface(material);
                var oblique = new Vector3(.8f, 0, .6f);
                Assert.That(RenderSurface(material, sun: oblique), Is.EqualTo(light));
                var shade = RenderSurface(material, sun: Vector3.right);
                Assert.That(light.r, Is.GreaterThan(shade.r + .1f));
                Assert.That(shade, Is.EqualTo(RenderSurface(material, sun: Vector3.back)));
                Assert.That(light.a, Is.EqualTo(original.a));
                Assert.That(shade.a, Is.EqualTo(original.a));
                Shader.SetGlobalFloat("_FFOneToonObjects", 1);
                Assert.That(RenderSurface(material, sun: oblique).r, Is.LessThan(light.r));
                material.SetFloat("_GlowMask", 1);
                material.SetTexture("_BumpMap", Texture2D.whiteTexture);
                var glow = RenderSurface(material);
                Shader.SetGlobalFloat("_FFOneCelShading", 0);
                Assert.That(RenderSurface(material), Is.EqualTo(glow));
            }
            finally
            {
                Shader.SetGlobalFloat("_FFOneToonObjects", objects);
                Shader.SetGlobalFloat("_FFOneCelShading", cel);
                Object.DestroyImmediate(paint);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void RailCrossingTheCameraDoesNotBringFarFogToTheNearPlane()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            var material = new Material(Shader.Find("FFOne/NativeWorld"));
            try
            {
                material.SetFloat("_Cull", 0);
                material.SetFloat("_FixedFogMode", 1);
                material.SetVector("_Color", Vector4.zero);
                material.SetVector("_Emission", new Vector4(.5f, 0, 0, 1));
                // Both ends lie outside the frustum. The pixel just to the right
                // of the centre is seven metres ahead, not halfway to the horizon.
                var near = RenderSurface(material, fog: new Vector4(0, 0, 1, .025f), depthSlope: 90);
                Assert.That(near.r, Is.GreaterThan(.85f));
                Assert.That(near.b, Is.LessThan(.02f));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void NanoStationScreensAnimateOverAStationaryBacking()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            const string path = "Assets/Characters/NPCs/npc_nano_station/Prefabs/npc_nano_station.prefab";
            var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var sources = prefab.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Distinct().ToArray();
            CheckStationScreens(suffix => sources.Single(m => m.mainTexture.name.Equals("dt_cpch_gm_machine_" + suffix,
                System.StringComparison.OrdinalIgnoreCase)));
        }

        [Test]
        public void GuideChangerUsesTheSameAnimatedPanelsAsTheNanoStation()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This render regression requires a graphics device.");
            const string path = "Assets/Environment/Interactive/Controls/GuideChanger/Materials/GuideChanger_GreatMachineMachine";
            CheckStationScreens(suffix => AssetDatabase.LoadAssetAtPath<Material>(path + suffix + ".mat"));
        }

        static void CheckStationScreens(System.Func<string, Material> source)
        {
            var grid = new Texture2D(4, 4, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    grid.SetPixel(x, y, new Color((x + 1) / 5f, (y + 1) / 5f, 0, 1));
            grid.Apply();
            try
            {
                // The two matching Retrobution Board_13 and Board_10 curves
                // in Effects #2018 and #2040 share a 100-frame loop at 30 Hz.
                CheckPanel("001", 25, 3, 0);
                CheckPanel("001", 50, 2, 0);
                CheckPanel("001", 100, 0, 0);
                CheckPanel("03", 9, 0, 0);
                CheckPanel("03", 10, 0, 3);
                CheckPanel("03", 21, 0, 2);
                CheckPanel("03", 31, 0, 1);
                CheckPanel("03", 41, 0, 0);
                CheckPanel("03", 110, 0, 3);
                CheckPanel("02", 25, 0, 0);
            }
            finally { Object.DestroyImmediate(grid); }

            void CheckPanel(string suffix, int frame, int x, int y)
            {
                var copy = new Material(source(suffix));
                try
                {
                    copy.mainTexture = grid;
                    copy.SetFloat("_Cull", 0);
                    copy.SetFloat("_AmbientEnabled", 0);
                    copy.SetVector("_Color", Vector4.zero);
                    copy.SetVector("_Emission", Vector4.one * .5f);
                    var a = RenderSurface(copy);
                    var b = RenderSurface(copy, seconds: frame / 30f);
                    Assert.That((Mathf.RoundToInt((b.r - a.r) * 5) + 4) % 4, Is.EqualTo(x), suffix);
                    Assert.That((Mathf.RoundToInt((b.g - a.g) * 5) + 4) % 4, Is.EqualTo(y), suffix);
                }
                finally { Object.DestroyImmediate(copy); }
            }
        }

        static Texture2D Ramp(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        static Vector3 Rgb(Color color) => new Vector3(color.r, color.g, color.b);

        static Color RenderSurface(Material material, float seconds = 0, Vector3 camera = default,
            Vector4 fog = default, float? foliageDepth = null, float depthSlope = 0, Vector3? sun = null,
            Material pants = null)
        {
            var mesh = new Mesh {
                vertices = new[] { new Vector3(-.9f, -.9f, -1 + depthSlope), new Vector3(.9f, -.9f, -1 - depthSlope),
                    new Vector3(.9f, .9f, -1 - depthSlope), new Vector3(-.9f, .9f, -1 + depthSlope) },
                normals = Enumerable.Repeat(Vector3.forward, 4).ToArray(),
                colors = Enumerable.Repeat(Color.white, 4).ToArray(),
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            bool withDepth = foliageDepth.HasValue || pants;
            var target = new RenderTexture(16, 16, withDepth ? 24 : 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(16, 16, TextureFormat.RGBA32, false, true);
            var commands = new CommandBuffer { name = "Isolated material regression" };
            var previousTarget = RenderTexture.active;
            var previousLight = Shader.GetGlobalVector("_MainLightPosition");
            var previousCamera = Shader.GetGlobalVector("_WorldSpaceCameraPos");
            var previousTime = Shader.GetGlobalVector("_Time");
            var previousFog = Shader.GetGlobalVector("_FFWorldFog");
            var previousAmbience = Shader.GetGlobalVector("_FFWorldAmbienceLight");
            Material leaves = null;
            try
            {
                target.Create();
                commands.SetRenderTarget(target);
                commands.ClearRenderTarget(withDepth, true, Color.clear);
                // Match ScriptableRenderer.SetCameraMatricesAndPos. The command
                // converts the projection to GPU space, including reversed Z.
                commands.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(-1, 1, -1, 1, .01f, 10));
                commands.SetGlobalVector("_MainLightPosition", sun ?? Vector3.forward);
                commands.SetGlobalVector("_WorldSpaceCameraPos", new Vector4(camera.x, camera.y, camera.z, 1));
                commands.SetGlobalVector("_Time", new Vector4(seconds / 20, seconds, seconds * 2, seconds * 3));
                commands.SetGlobalVector("_FFWorldFog", fog);
                commands.SetGlobalVector("_FFWorldAmbienceLight", Vector4.zero);
                var leafTransform = Matrix4x4.Translate(Vector3.forward * (1 - foliageDepth.GetValueOrDefault()));
                if (foliageDepth.HasValue)
                {
                    leaves = new Material(Shader.Find("FFOne/NativeWorld"));
                    leaves.SetFloat("_Cull", 0);
                    leaves.SetFloat("_DepthCutout", 1);
                    leaves.SetVector("_Color", Vector4.zero);
                    leaves.SetVector("_Emission", new Vector4(0, .5f, 0, 1));
                    commands.DrawMesh(mesh, leafTransform, leaves, 0, 0);
                }
                var patch = pants ? Matrix4x4.Scale(new Vector3(.1f, .1f, 1)) : Matrix4x4.identity;
                commands.DrawMesh(mesh, patch, material, 0, 0);
                if (pants) commands.DrawMesh(mesh, Matrix4x4.Translate(Vector3.forward * .05f) * patch, pants, 0, 0);
                if (leaves)
                {
                    // Mirror the renderer feature and its transparent queue order.
                    commands.DrawMesh(mesh, leafTransform, leaves, 0, 1);
                    commands.DrawMesh(mesh, Matrix4x4.identity, material, 0, 1);
                }
                Graphics.ExecuteCommandBuffer(commands);
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 16, 16), 0, 0);
                return pixels.GetPixel(8, 8);
            }
            finally
            {
                RenderTexture.active = previousTarget;
                Shader.SetGlobalVector("_MainLightPosition", previousLight);
                Shader.SetGlobalVector("_WorldSpaceCameraPos", previousCamera);
                Shader.SetGlobalVector("_Time", previousTime);
                Shader.SetGlobalVector("_FFWorldFog", previousFog);
                Shader.SetGlobalVector("_FFWorldAmbienceLight", previousAmbience);
                commands.Dispose();
                if (leaves) Object.DestroyImmediate(leaves);
                target.Release();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
