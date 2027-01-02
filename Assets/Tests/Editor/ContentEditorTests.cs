using System;
using System.Collections.Generic;
using System.IO;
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
    public sealed class ContentEditorTests
    {
        [Test]
        public void NpcCopyKeepsVoiceAndCreatesIndependentStringsAndMedia()
        {
            var table = JObject.Parse(@"{
                'm_pNpcData':[{'m_iNpcNumber':3630,'m_iNpcName':1,'m_iComment':1}],
                'm_pNpcStringData':[{}, {'m_strName':'Alex', 'm_strComment2':'Voice'}]
            }");
            MediaPicker.Assign(table, 3630, "Greeting", "ru", "audio/test");
            var source = (JObject)table["m_pNpcData"][0];
            var copy = NpcWindow.Duplicate(table, source);
            Assert.AreEqual(3631, (int)copy["m_iNpcNumber"]);
            Assert.AreEqual(2, (int)copy["m_iNpcName"]);
            Assert.AreEqual(2, (int)copy["m_iComment"]);
            Assert.AreEqual("Voice", (string)table["m_pNpcStringData"][2]["m_strComment2"]);
            Assert.AreEqual("Alex", (string)table["m_pNpcStringData"][1]["m_strName"]);
            Assert.AreEqual(3631, (int)table[NpcMediaBinding.Table][1]["m_iNpcNumber"]);
            Assert.AreEqual(3630, (int)table[NpcMediaBinding.Table][0]["m_iNpcNumber"]);
        }

        [Test]
        public void HnpcSlotsRetainTexturesAndFilterBySkeleton()
        {
            var rows = JArray.Parse(@"[
                {'gender':'male','parts':[{'kind':'hair','trueName':'a','textures':['x','y']}]},
                {'gender':'female','parts':[{'kind':'hair','trueName':'b','textures':['z']}]}
            ]");
            Assert.AreEqual("y", (string)HnpcWindow.PartsFor(rows, "male", "hair").Single()["textures"][1]);
            Assert.IsEmpty(HnpcWindow.PartsFor(rows, "male", "shirt"));
        }

        [Test]
        public void TranslationChecksRepeatedPlaceholdersAndEmptyValues()
        {
            TextWindow.ValidatePair("key", "Test {0} %s", "%s Тест {0}");
            Assert.Throws<InvalidDataException>(() => TextWindow.ValidatePair("key", "Test {0} {0}", "Тест {0}"));
            Assert.Throws<InvalidDataException>(() => TextWindow.ValidatePair("key", "Test", " "));
        }

        [Test]
        public void SaveKeepsExternalChangesAndAllowsRepeatedEdits()
        {
            var directory = Directory.CreateDirectory("Library/EditorTableTest-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory.FullName, "NPCs.json");
            try
            {
                File.WriteAllText(path, "{\"x\":1}");
                var store = new AuthoringStore(directory.FullName);
                var document = store.Server("NPCs.json");
                document["x"] = 2;
                store.Save();
                document["x"] = 3;
                store.Save();
                Assert.AreEqual(3, (int)JObject.Parse(File.ReadAllText(path))["x"]);
                File.WriteAllText(path, "{\"x\":4}");
                document["x"] = 5;
                Assert.Throws<IOException>(store.Save);
                Assert.AreEqual(4, (int)JObject.Parse(File.ReadAllText(path))["x"]);
            }
            finally
            {
                File.Delete(path);
                directory.Delete();
            }
        }

        [TestCase("en")]
        [TestCase("ru")]
        public void TranslationEditorReadsPublishedKeysAndOnlyMirrorsChanges(string language)
        {
            var current = AssetDatabase.LoadAssetAtPath<NativeDataDocument>($"Assets/Data/Localization/Documents/{language}.asset");
            Assert.IsTrue(JToken.DeepEquals(current.ToToken()["entries"], new AuthoringStore().Language(language)));
            var source = JObject.Parse("{'unchanged':'source','other':'preserve'}");
            var original = JObject.Parse("{'unchanged':'published','key':'old'}");
            var edited = JObject.Parse("{'unchanged':'published','key':'new'}");
            AuthoringStore.CopyTranslations(source, original, edited);
            Assert.AreEqual("source", (string)source["unchanged"]);
            Assert.AreEqual("preserve", (string)source["other"]);
            Assert.AreEqual("new", (string)source["key"]);
        }

        [Test]
        public void StageNpcAndMissionEditsWithoutChangingOtherCompactRows()
        {
            string directory = Path.GetFullPath(Path.Combine(FFOne.Editor.Integration.DevelopmentSettings.ServerDirectory, "tabledata"));
            if (!File.Exists(Path.Combine(directory, "authoring", "xdt.py")))
                Assert.Ignore("The authoring workspace requires RustyFusion/tabledata.");
            var store = new AuthoringStore(directory);
            var edits = store.Xdt("m_pNpcTable", "m_pMissionTable");
            var npc = edits["m_pNpcTable"]["m_pNpcData"][1];
            var task = edits["m_pMissionTable"]["m_pMissionData"][1];
            npc["m_iHP"] = (int)npc["m_iHP"] + 1;
            task["m_iSTGrantTimer"] = (int)task["m_iSTGrantTimer"] + 1;
            MediaPicker.Assign((JObject)edits["m_pNpcTable"], (int)npc["m_iNpcNumber"], "Greeting", "ru", "audio/test");
            var files = new Dictionary<string, string>();
            var native = new Dictionary<string, string>();
            store.StageTables(edits, files, native);
            foreach (string name in new[] { "npc.jsonl", "mission.jsonl" })
            {
                string path = Path.Combine(directory, "authoring", name);
                var previous = File.ReadAllLines(path);
                var next = files[path].TrimEnd().Split('\n');
                Assert.AreEqual(previous.Length, next.Length);
                Assert.AreNotEqual(previous[1], next[1]);
                Assert.AreEqual(1, next.Where((line, i) => line.TrimEnd() != previous[i]).Count(), name);
            }
            StringAssert.Contains("audio/test", native[AuthoringStore.XdtAsset]);
            StringAssert.Contains("audio/test", files[Path.Combine(directory, "xdt.json")]);
            Assert.IsFalse(store.ChangedOnDisk());
        }

        [Test]
        public void TranslationEditorCanLookUpExactKeyAndClearResults()
        {
            var window = ScriptableObject.CreateInstance<TextWindow>();
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                var list = root.Q<ListView>();
                var status = root.Q<Label>(className: "author-status");
                var search = root.Q<TextField>(className: "author-search");
                Assert.IsFalse(status.ClassListContains("error"), status.text);
                search.value = "content.npc.646.name";
                CollectionAssert.AreEqual(new[] { search.value }, list.itemsSource);
                Assert.IsFalse(list.ClassListContains("text-hidden"));
                search.value = "ffone-unknown-test-90d778f";
                Assert.AreEqual(0, list.itemsSource.Count);
                Assert.IsTrue(list.ClassListContains("text-hidden"));
                Assert.IsFalse(status.ClassListContains("error"), status.text);
                Assert.IsFalse(window.hasUnsavedChanges);
            }
            finally { window.Close(); }
        }

        [TestCase(typeof(NpcWindow), "Fusion Eduardo")]
        [TestCase(typeof(HnpcWindow), "646")]
        [TestCase(typeof(QuestWindow), "этап 657")]
        [TestCase(typeof(LootWindow), "Fusion")]
        [TestCase(typeof(PlacementWindow), "")]
        public void EditorsReadSearchAndClearWithoutMutatingData(Type type, string query)
        {
            if (!File.Exists(Path.Combine(FFOne.Editor.Integration.DevelopmentSettings.ServerDirectory, "tabledata", "xdt.json")))
                Assert.Ignore("The authoring workspace requires RustyFusion/tabledata.");
            var window = (AuthoringWindow)ScriptableObject.CreateInstance(type);
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                var list = root.Q<ListView>();
                var status = root.Q<Label>(className: "author-status");
                var search = root.Q<TextField>(className: "author-search");
                Assert.IsFalse(status.ClassListContains("error"), status.text);
                search.value = query;
                Assert.IsFalse(status.ClassListContains("error"), status.text);
                Assert.Greater(list.itemsSource.Count, 0, type.Name);
                Assert.Greater(root.Q(className: "author-body").childCount, 0);
                search.value = "ffone-unknown-test-90d778f";
                Assert.AreEqual(0, list.itemsSource.Count);
                Assert.AreEqual(0, root.Q(className: "author-body").childCount);
                Assert.IsFalse(window.hasUnsavedChanges);
            }
            finally { window.Close(); }
        }
    }
}
