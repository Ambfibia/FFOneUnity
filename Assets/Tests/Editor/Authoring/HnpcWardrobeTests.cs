using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class HnpcWardrobeTests
    {
        HnpcWardrobe wardrobe;

        [OneTimeSetUp]
        public void SetUp() => wardrobe = new HnpcWardrobe();

        [Test]
        public void FullInventoryUsesPublishedVisualsAndGenderRestrictions()
        {
            Assert.Greater(wardrobe.Choices("male", "shirt").Count, 700);
            Assert.Greater(wardrobe.Choices("female", "rightWeapon").Count, 800);
            Assert.True(wardrobe.Choices("male", "shirt").ContainsKey(51));
            Assert.False(wardrobe.Choices("female", "shirt").ContainsKey(51));
            Assert.True(wardrobe.Choices("female", "shirt").ContainsKey(107));
            Assert.False(wardrobe.Choices("male", "shirt").ContainsKey(107));
            foreach (string gender in new[] { "male", "female" })
            {
                foreach (int id in wardrobe.Choices(gender, "face").Keys)
                    for (int eye = 0; eye < wardrobe.EyeColors.Count; eye++)
                        Assert.IsNotEmpty((string)wardrobe.MakePart(gender, "face", id, eye)["playerTextures"][0]);
                foreach (int id in wardrobe.Choices(gender, "hair").Keys)
                    Assert.IsNotEmpty((string)wardrobe.MakePart(gender, "hair", id, 0)["hatModel"]);
            }
        }

        [Test]
        public void GenderSwitchSurvivesReopeningAndPreservesOriginalNpcOnlyParts()
        {
            var document = AssetDatabase.LoadAssetAtPath<NativeDataDocument>("Assets/Data/Tables/data/hnpc/catalog.asset");
            var item = document.ToToken()["appearances"].Single(a => (int)a["index"] == 153);
            var original = item["parts"].DeepClone();
            wardrobe.SwitchGender(item, "female");
            Assert.AreEqual("female", (string)item["gender"]);
            Assert.IsTrue(item["parts"].All(p => wardrobe.Choices("female", (string)p["kind"]).ContainsKey((int)p["playerItemId"])));
            var edited = item["parts"].DeepClone();
            var staged = ScriptableObject.CreateInstance<NativeDataDocument>();
            try
            {
                staged.Import(item.ToString());
                var reopened = staged.ToToken();
                wardrobe.SwitchGender(reopened, "male");
                Assert.IsTrue(JToken.DeepEquals(original, reopened["parts"]));
                wardrobe.SwitchGender(reopened, "female");
                Assert.IsTrue(JToken.DeepEquals(edited, reopened["parts"]));
            }
            finally { Object.DestroyImmediate(staged); }
        }

        [TestCase("male", 1, 1)]
        [TestCase("female", 6, 25)]
        public void PlayerOutfitRendersWithHatVariantsAndSharedBackRig(string gender, int face, int hair)
        {
            var parts = new JArray();
            foreach (var (slot, id) in new[] { ("face", face), ("hair", hair), ("shirt", 1), ("pants", 1),
                         ("shoes", 1), ("back", 4), ("glasses", 2), ("rightWeapon", 701), ("hat", 44) })
                parts.Add(wardrobe.MakePart(gender, slot, id, 3));
            var appearance = new JObject
            {
                ["index"] = 1, ["gender"] = gender, ["height"] = 2, ["shape"] = 1,
                ["skinColor"] = 10, ["hairColor"] = 6, ["parts"] = parts
            };
            var result = NativeAvatarPreview.HnpcParts(appearance).ToDictionary(p => (string)p.Definition["kind"]);
            Assert.IsFalse(result.ContainsKey("hair"));
            Assert.IsFalse(result.ContainsKey("glasses"));
            StringAssert.Contains("_type02", result["face"].ModelPath);
            StringAssert.EndsWith("_d.png", result["face"].TextureName);
            Assert.IsNotNull(result["back"].Definition["actorSkinCombinerClothesIndex"]);
            Assert.IsNull(result["rightWeapon"].Definition["actorSkinCombinerClothesIndex"]);
            Assert.AreEqual(9, parts.Count);
            var root = new GameObject("HNPC wardrobe test");
            try
            {
                var avatar = root.AddComponent<NativeAvatarPreview>();
                avatar.ApplyHnpc(1, appearance);
                Assert.IsTrue(avatar.IsReady, avatar.LastError);
                Assert.IsNull(avatar.LastError);
                parts.Last.Replace(wardrobe.MakePart(gender, "hat", 1, 0));
                result = NativeAvatarPreview.HnpcParts(appearance).ToDictionary(p => (string)p.Definition["kind"]);
                StringAssert.Contains("_type02", result["hair"].ModelPath);
                Assert.IsTrue(result.ContainsKey("glasses"));
                avatar.ApplyHnpc(1, appearance);
                Assert.IsNull(avatar.LastError);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NarrowInspectorCanTryOnItemsWithoutLosingSearchOrThePreviewCamera()
        {
            if (!System.IO.File.Exists(System.IO.Path.Combine(FFOne.Editor.Integration.DevelopmentSettings.ServerDirectory, "tabledata", "xdt.json")))
                Assert.Ignore("The authoring workspace requires RustyFusion/tabledata.");
            var window = ScriptableObject.CreateInstance<HnpcWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(50, 50, 385, 765);
                var root = window.rootVisualElement;
                var preview = root.Q(className: "npc-preview");
                Assert.NotNull(preview, root.Q<Label>(className: "author-status").text);
                static void Press(Button button)
                {
                    using var evt = NavigationSubmitEvent.GetPooled();
                    evt.target = button;
                    button.SendEvent(evt);
                }
                Press(root.Q<Button>(className: "hnpc-outfit"));
                Button Shirt() => root.Q(className: "hnpc-slots").Q<Button>(className: "hnpc-choice");
                Press(Shirt());
                var list = root.Q<ListView>(className: "hnpc-list");
                Assert.Greater(list.itemsSource.Count, 700);
                var search = root.Q<TextField>(className: "hnpc-search");
                search.value = "67";
                list.selectedIndex = 0;
                StringAssert.StartsWith("67 ", root.Q<Label>(className: "hnpc-selected").text);
                Assert.IsTrue(window.hasUnsavedChanges);
                Press(root.Q<Button>(className: "hnpc-close"));
                StringAssert.StartsWith("67 ", Shirt().text);
                Press(Shirt());
                Assert.AreEqual("67", root.Q<TextField>(className: "hnpc-search").value);
                Press(root.Q<Button>(className: "hnpc-close"));
                Press(root.Q<Button>(className: "hnpc-body"));
                Press(root.Q<Button>(className: "hnpc-female"));
                Press(root.Q(className: "hnpc-eye").Q<Button>());
                Assert.AreSame(preview, root.Q(className: "npc-preview"));
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }
    }
}
