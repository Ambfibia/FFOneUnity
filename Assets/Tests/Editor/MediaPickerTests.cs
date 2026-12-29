using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using FFOne.UI;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class MediaPickerTests
    {
        static JObject Table() => JObject.Parse(@"{
            'm_pNpcData': [
                { 'm_iNpcNumber': 53, 'm_iNpcName': 1, 'm_iComment': 2, 'm_iIcon1': 1 },
                { 'm_iNpcNumber': 41, 'm_iNpcName': 1, 'm_iComment': 2, 'm_iIcon1': 1 }
            ],
            'm_pNpcIconData': [{}, { 'm_iIconType': 4, 'm_iIconNumber': 49 }],
            'm_pNpcStringData': [{}, { 'm_strName': 'Owner' }, { 'm_strComment2': 'Shared' }]
        }");

        [Test]
        public void IndividualAssignmentsKeepSharedBanksAndFallBackByLocale()
        {
            var table = Table();
            var original = table.DeepClone();
            MediaPicker.Assign(table, 41, "Greeting", "ru", "first");
            MediaPicker.Assign(table, 41, "Greeting", "ru", "replacement");
            MediaPicker.Assign(table, 41, "Greeting", "en", "english");
            MediaPicker.Assign(table, 41, "Farewell", "en", "goodbye");
            MediaPicker.Assign(table, 41, "Portrait", "ru", "image");
            Assert.That(table[NpcMediaBinding.Table].Count(), Is.EqualTo(3));
            var document = ScriptableObject.CreateInstance<NativeDataDocument>();
            try
            {
                document.Import(new JObject { ["m_pNpcTable"] = table }.ToString());
                var world = WorldNpcCatalog.Read(document);
                var ui = GameplayUiCatalog.FromDocument(document);
                Assert.That(world.Find(41).VoiceOwner, Is.EqualTo("Shared"));
                Assert.That(world.Find(53).VoiceAddress("Greeting", "ru"), Is.Null);
                Assert.That(world.Find(41).VoiceAddress("Greeting", "ru"), Is.EqualTo("replacement"));
                Assert.That(world.Find(41).VoiceAddress("Greeting", "en"), Is.EqualTo("english"));
                Assert.That(world.Find(41).VoiceAddress("Farewell", "ru"), Is.EqualTo("goodbye"));
                Assert.That(world.Find(41).VoiceAddress("NiceJob", "ru"), Is.Null);
                Assert.That(ui.NpcPortrait(41, "ru"), Is.EqualTo("image"));
                Assert.That(ui.NpcPortrait(41), Is.EqualTo("icons/entities/npc/npcicon_49"));
                Assert.That(ui.NpcPortrait(53, "ru"), Is.EqualTo(ui.NpcPortrait(41)));
            }
            finally { Object.DestroyImmediate(document); }

            MediaPicker.Assign(table, 41, "Greeting", "ru", null);
            Assert.That((string)table[NpcMediaBinding.Table][0]["en"], Is.EqualTo("english"));
            MediaPicker.Assign(table, 41, "Greeting", "en", null);
            MediaPicker.Assign(table, 41, "Farewell", "en", null);
            MediaPicker.Assign(table, 41, "Portrait", "ru", null);
            Assert.That(JToken.DeepEquals(table, original), Is.True);
        }

        [Test]
        public void OpeningPickerDisplaysCurrentAssignmentsWithoutChangingXdt()
        {
            var table = Table();
            MediaPicker.Assign(table, 53, "Portrait", "en", "icons/entities/npc/npcicon_49");
            var original = table.DeepClone();
            var view = MediaPicker.Create(table, (JObject)table["m_pNpcData"][0], () => Assert.Fail("Unexpected edit"));
            var en = view.Q(className: "media-en").Q<ObjectField>();
            var ru = view.Q(className: "media-ru").Q<ObjectField>();
            Assert.That(en.objectType, Is.EqualTo(typeof(Texture2D)));
            Assert.That(en.value, Is.InstanceOf<Texture2D>());
            Assert.That(ru.value, Is.Null);
            Assert.That(JToken.DeepEquals(table, original), Is.True);
        }

        [Test]
        public void LocaleActionsFollowSelectionWithoutPublishingOnDrop()
        {
            var table = Table();
            MediaPicker.Assign(table, 53, "Portrait", "en", "icons/entities/npc/npcicon_49");
            int edits = 0;
            var view = MediaPicker.Create(table, (JObject)table["m_pNpcData"][0], () => ++edits);
            var window = ScriptableObject.CreateInstance<EditorWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view);
                static void Press(Button button)
                {
                    using var submit = NavigationSubmitEvent.GetPooled();
                    submit.target = button;
                    button.SendEvent(submit);
                }
                static bool Visible(VisualElement row, string action) =>
                    !row.Q<Button>(className: "media-" + action).ClassListContains("ff-admin-hidden");
                var en = view.Q(className: "media-en");
                var ru = view.Q(className: "media-ru");
                var field = ru.Q<ObjectField>();
                var portrait = en.Q<ObjectField>().value;
                Assert.That(Visible(view, "voice"), Is.False);
                Assert.That(Visible(en, "reset"), Is.True);
                Assert.That(Visible(ru, "reset"), Is.False);
                Assert.That(Visible(ru, "assign"), Is.False);
                Assert.That(Visible(ru, "import"), Is.True);
                Assert.That(MediaPicker.DropCandidate(new[] { portrait, portrait }, field.objectType), Is.Null);
                field.value = MediaPicker.DropCandidate(new[] { portrait }, field.objectType);
                Assert.That(Visible(ru, "assign"), Is.True);
                Assert.That(Visible(ru, "import"), Is.False);
                Assert.That(edits, Is.Zero);
                Press(en.Q<Button>(className: "media-reset"));
                Assert.That(Visible(en, "reset"), Is.False);
                Assert.That(field.value, Is.EqualTo(portrait));
                Press(ru.Q<Button>(className: "media-cancel"));
                Assert.That(field.value, Is.Null);
                Assert.That(Visible(ru, "assign"), Is.False);
                Press(view.Q<Button>(className: "media-audio-tab"));
                Assert.That(Visible(view, "portrait"), Is.False);
                Assert.That(Visible(view, "voice"), Is.True);
                Assert.That(field.objectType, Is.EqualTo(typeof(AudioClip)));
                Assert.That(MediaPicker.DropCandidate(new[] { portrait }, field.objectType), Is.Null);
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Audio/Voice/en/NPCs/dexter/voice_en_dexter_greeting_01.ogg");
                field.value = MediaPicker.DropCandidate(new Object[] { clip }, field.objectType);
                Assert.That(Visible(ru, "assign"), Is.True);
                view.Q<DropdownField>().index = 1;
                Assert.That(Visible(ru, "assign"), Is.False);
                Assert.That(edits, Is.EqualTo(1));
                Assert.That(table[NpcMediaBinding.Table], Is.Null);
            }
            finally { window.Close(); }
        }

        [TestCase("Assets/UI/Icons/entities/npc/npcicon_49.png", true)]
        [TestCase("Assets/Audio/Voice/en/NPCs/dexter/voice_en_dexter_greeting_01.ogg", false)]
        public void PublishAddsNewAddressOnceAndPreservesCustomKeys(string source, bool portrait)
        {
            // Use an isolated, non-persisted Addressables setup and disposable copies.
            string name = "__Media" + Guid.NewGuid().ToString("N");
            string root = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
            Assert.That(root, Is.EqualTo("Assets/" + name));
            var settings = AddressableAssetSettings.Create(root, "MediaTestSettings", false, false);
            string file = Path.GetFullPath("Logs/" + name + Path.GetExtension(source));
            var document = ScriptableObject.CreateInstance<NativeDataDocument>();
            try
            {
                File.Copy(source, file);
                var asset = MediaAssets.ImportFile(file, root, portrait);
                var duplicate = MediaAssets.ImportFile(file, root, portrait);
                Assert.That(asset, Is.Not.EqualTo(duplicate));
                string path = AssetDatabase.GetAssetPath(asset);
                string guid = AssetDatabase.AssetPathToGUID(path);
                string address = MediaAssets.Publish(asset, settings);
                Assert.That(address, Is.EqualTo("ffone/" + guid));
                Assert.That(MediaAssets.Resolve(address, asset.GetType()), Is.EqualTo(asset));
                Assert.That(settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(duplicate))), Is.Null);
                var table = Table();
                MediaPicker.Assign(table, 41, portrait ? "Portrait" : "Greeting", "ru", address);
                MediaAssets.ValidateBindings(table, settings);
                document.Import(new JObject { ["m_pNpcTable"] = table }.ToString());
                Assert.That(MediaAssets.BoundGuids(document), Is.EquivalentTo(new[] { guid }));
                settings.FindAssetEntry(guid).SetAddress("custom/keep", false);
                Assert.Throws<InvalidDataException>(() => MediaAssets.ValidateBindings(table, settings));
                Assert.That(MediaAssets.Publish(asset, settings), Is.EqualTo("custom/keep"));
            }
            finally
            {
                Object.DestroyImmediate(document);
                foreach (var group in settings.groups.ToArray())
                {
                    if (!group || EditorUtility.IsPersistent(group)) continue;
                    foreach (var schema in group.Schemas.ToArray())
                        if (schema && !EditorUtility.IsPersistent(schema)) Object.DestroyImmediate(schema);
                    Object.DestroyImmediate(group);
                }
                Object.DestroyImmediate(settings);
                AssetDatabase.DeleteAsset(root);
                if (File.Exists(file)) File.Delete(file);
            }
        }
    }
}
