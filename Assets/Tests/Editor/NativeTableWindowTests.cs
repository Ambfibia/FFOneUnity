using System;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class NativeTableWindowTests
    {
        static void Press(Button button)
        {
            Assert.IsNotNull(button);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        [TestCase(385)]
        [TestCase(980)]
        public void XdtHasSearchableNamedRowsAndBackRestoresTheSection(int width)
        {
            var window = ScriptableObject.CreateInstance<NativeTableWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(50, 50, width, 740);
                var root = window.rootVisualElement;
                var search = root.Q<TextField>(className: "author-search");
                var list = root.Q<ListView>();
                var body = root.Q(className: "author-body");
                search.value = "m_pNanoTable";
                Press(body.Query<Button>().ToList().Single(button => button.text.StartsWith("m_pNanoData ")));
                Assert.That(list.itemsSource.Count, Is.GreaterThan(30));
                search.value = "buttercup";
                Assert.That(((AuthoringRow)list.selectedItem).Title, Does.Contain("Buttercup"));
                Assert.That(body.Query<TextField>().ToList().Single(field => field.label == "m_iNanoNumber").isReadOnly, Is.True);
                search.value = "#1";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                Assert.That(((AuthoringRow)list.selectedItem).Title, Does.Contain("Buttercup"));
                search.value = "no-match-088cb47b";
                Assert.That(list.itemsSource.Count, Is.Zero);
                Assert.That(body.childCount, Is.Zero);
                Press(root.Q<Button>(className: "table-back"));
                Assert.That(search.value, Is.EqualTo("m_pNanoTable"));
                Assert.That(((AuthoringRow)list.selectedItem).Title, Does.Contain("Нано").And.Contain("m_pNanoTable"));
                Press(root.Q<Button>(className: "table-library"));
                search.value = "data/character_creation/avatar_items";
                Press(body.Query<Button>().ToList().First());
                Assert.That(root.Q<Label>(className: "table-location").text, Does.EndWith("avatar_items.json"));
                Assert.That(window.hasUnsavedChanges, Is.False);
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }

        [Test]
        public void LocalEditsAreStagedAcrossRowsAndSavedWithTheOriginalGuid()
        {
            string path = "Assets/__NativeTable_" + Guid.NewGuid().ToString("N") + ".asset";
            var document = ScriptableObject.CreateInstance<NativeDataDocument>();
            var window = ScriptableObject.CreateInstance<NativeTableWindow>();
            try
            {
                document.Identity = "local.json";
                document.Import("[{\"name\":\"one\",\"id\":1},{\"name\":\"two\",\"id\":2}]");
                AssetDatabase.CreateAsset(document, path);
                string guid = AssetDatabase.AssetPathToGUID(path);
                window.ShowUtility();
                window.SwitchDocument(path);
                var root = window.rootVisualElement;
                var body = root.Q(className: "author-body");
                TextField Field(string key) => body.Query<TextField>().ToList().Single(field => field.label == key);
                Field("name").value = "  пример  ";
                root.Q<ListView>().selectedIndex = 1;
                Field("id").value = "18446744073709551615";
                Assert.IsTrue(window.hasUnsavedChanges);
                Assert.That(document.ToJson(), Does.Contain("one"));
                Press(root.Q<Button>(className: "author-save"));
                Assert.IsFalse(window.hasUnsavedChanges, root.Q<Label>(className: "author-status").text);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                Assert.That(AssetDatabase.LoadAssetAtPath<NativeDataDocument>(path).ToJson(),
                    Is.EqualTo("[{\"name\":\"  пример  \",\"id\":1},{\"name\":\"two\",\"id\":18446744073709551615}]"));
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
                AssetDatabase.DeleteAsset(path);
            }
        }
    }
}
