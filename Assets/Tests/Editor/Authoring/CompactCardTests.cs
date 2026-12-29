using System.IO;
using System.Linq;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class CompactCardTests
    {
        [SetUp]
        public void RequireTables()
        {
            if (!File.Exists(Path.Combine(FFOne.Editor.Integration.DevelopmentSettings.ServerDirectory, "tabledata", "xdt.json")))
                Assert.Ignore("The authoring workspace requires RustyFusion/tabledata.");
        }

        [Test]
        public void NpcMarkersHideQuestCreationAndMediaIsStillAccessible()
        {
            var window = ScriptableObject.CreateInstance<NpcWindow>();
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                root.Q<DropdownField>(className: "npc-filter").value = "Точки и маркеры";
                var actions = root.Q(className: "npc-shortcuts").Query<Button>().ToList();
                Assert.IsTrue(actions.Any(b => b.text == "На карту"));
                Assert.IsFalse(actions.Any(b => b.text == "+ Квест"));
                var media = root.Q<Foldout>(className: "npc-media");
                Assert.IsFalse(media.value);
                media.value = true;
                Assert.IsNotNull(media.Q<Button>(className: "media-audio-tab"));
                Assert.IsFalse(window.hasUnsavedChanges);
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }

        [Test]
        public void QuestKeepsBothContactsAndOneTranslationAction()
        {
            var window = ScriptableObject.CreateInstance<QuestWindow>();
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                root.Q<TextField>(className: "author-search").value = "этап 657";
                var task = ((AuthoringRow)root.Q<ListView>().selectedItem).Value;
                var actors = root.Q(className: "quest-actors").Query<Button>().ToList();
                Assert.IsTrue(actors.Any(b => b.text.StartsWith($"{task["m_iHNPCID"]} ")));
                Assert.IsTrue(actors.Any(b => b.text.StartsWith($"{task["m_iHTerminatorNPCID"]} ")));
                var actions = root.Q(className: "quest-actions").Query<Button>().ToList();
                Assert.AreEqual(1, actions.Count(b => b.text == "Открыть NPC"));
                Assert.AreEqual(1, actions.Count(b => b.text == "Перевод EN / RU"));
                Assert.IsFalse(root.Q<Foldout>(className: "quest-reward").value);
                Assert.IsFalse(window.hasUnsavedChanges);
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }

        [Test]
        public void ItemWeightOverrideCanBeEditedAndRemovedWithoutReopeningGroup()
        {
            var window = ScriptableObject.CreateInstance<LootWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(50, 50, 380, 715);
                var root = window.rootVisualElement;
                root.Q(className: "author-tools").Q<DropdownField>().value = LootData.Tables["ItemSets"].title;
                var set = ((AuthoringRow)root.Q<ListView>().selectedItem).Value;
                string key = set["ItemReferenceIDs"][0].ToString();
                var weights = (JObject)set["AlterItemWeightMap"];
                var group = root.Q(className: "author-body").Q<Foldout>();
                group.value = true;
                var toggle = group.Q<Toggle>(className: "author-choice-label");
                Assert.IsFalse(window.hasUnsavedChanges);
                toggle.value = false;
                toggle.value = true;
                Assert.AreEqual((int)set["DefaultItemWeight"], (int)weights[key]);
                group.Q<LongField>().value = 23;
                Assert.AreEqual(23, (int)weights[key]);
                toggle.value = false;
                Assert.IsNull(weights[key]);
                Assert.IsTrue(group.value);
                Assert.IsTrue(window.hasUnsavedChanges);
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }
    }
}
