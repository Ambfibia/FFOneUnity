using System;
using System.Collections;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class LocalizationPatchTests
    {
        string path;

        [SetUp]
        public void SetUp()
        {
            path = Path.Combine(Path.GetTempPath(), $"FFOne-{Guid.NewGuid():N}", "ToSer", "FFOne_Localization_Patch.json");
        }

        [TearDown]
        public void TearDown()
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(path));
            if (!folder.Exists) return;
            File.Delete(path);
            folder.Delete();
            folder.Parent.Delete();
        }

        static string Original(string key, string language) => key switch
        {
            "ui.test" or "ui.duplicate" => language == "ru" ? "Добавить" : "Add",
            "ui.fallback" => language == "ru" ? null : "No translation",
            "ui.template" => language == "ru" ? "{name}, счёт %d" : "{name}, score %d",
            _ => null
        };

        [Test]
        public void EqualCaptionsUseTheirOwnKeysAndPlainTextHasNoBinding()
        {
            var first = new Label(LocalizationCatalog.Lookup("ui.buddy.add", "ru"));
            var second = new Label(first.text);
            second.SetCopy(LocalizationCatalog.Lookup("ui.email.calculator.add", "ru"));
            Assert.AreEqual(first.text, second.text);
            Assert.AreEqual("ui.buddy.add", LocalizationTarget.Key(first));
            Assert.AreEqual("ui.email.calculator.add", LocalizationTarget.Key(second));
            Assert.IsNull(LocalizationTarget.Key(new Label(new string(first.text.ToCharArray()))));
            const string template = "ui.hud.chat.reward.taros";
            var reward = new Label(LocalizationCatalog.Lookup(template).Substitute("{amount}", "22").WithPrefix("12:20 "));
            Assert.AreEqual(template, LocalizationTarget.Key(reward));
            var root = new VisualElement();
            root.Add(reward);
            LocalizationTarget.Refresh(root, template, "ru");
            Assert.AreEqual("12:20 " + LocalizationCatalog.Original(template, "ru").Replace("{amount}", "22"), reward.text);
        }

        [Test]
        public void SearchFieldExposesOnlyItsHintAndPreservesTypedText()
        {
            const string key = "ui.admin.name_or_id";
            var field = new TextField();
            field.textEdition.placeholder = LocalizationCatalog.Lookup(key);
            var input = (TextElement)field.textEdition;
            Assert.AreEqual(key, LocalizationTarget.Key(input));
            field.value = LocalizationCatalog.Lookup("ui.admin.character");
            Assert.IsNull(LocalizationTarget.Key(input));
            LocalizationTarget.Refresh(field, null, "ru");
            Assert.AreEqual(LocalizationCatalog.Original("ui.admin.character", "en"), field.value);
            Assert.AreEqual(LocalizationCatalog.Original(key, "ru"), field.textEdition.placeholder);
        }

        [UnityTest]
        public IEnumerator EditorPreviewsAndAcceptsExportWithoutWritingToProject()
        {
            const string key = "ui.admin.character";
            var patch = new LocalizationPatch(path, LocalizationCatalog.Original);
            patch.Save(key, "Test hero", "Тестовый герой");
            var window = UnityEngine.ScriptableObject.CreateInstance<TextWindow>();
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                var body = root.Q<ListView>();
                window.PreviewFile(path);
                yield return null;
                yield return null;
                Assert.IsFalse(window.hasUnsavedChanges);
                Assert.AreEqual(1, body.itemsSource.Count);
                var preview = body.Query<Label>(className: "author-note").ToList();
                StringAssert.Contains(LocalizationCatalog.Original(key, "en"), preview[0].text);
                StringAssert.Contains(LocalizationCatalog.Original(key, "ru"), preview[1].text);
                var changes = body.Query<TextField>().ToList();
                Assert.AreEqual("Test hero", changes[0].value);
                Assert.AreEqual("Тестовый герой", changes[1].value);
                Assert.IsTrue(changes.All(field => field.isReadOnly));
                var accept = root.Q<Button>(className: "text-accept");
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = accept;
                accept.SendEvent(submit);
                Assert.IsTrue(window.hasUnsavedChanges);
                var fields = body.Query<TextField>().ToList();
                Assert.AreEqual("Test hero", fields[0].value);
                Assert.AreEqual("Тестовый герой", fields[1].value);
                Assert.IsFalse(fields[0].isReadOnly);
                window.PreviewFile(path);
                Assert.AreEqual("Новых правок нет.", root.Q<Label>(className: "author-status").text);
            }
            finally
            {
                window.DiscardChanges();
                window.Close();
            }
        }

        [Test]
        public void PatchKeepsOriginalsAndOnlyTheChangedKeysAcrossSessions()
        {
            var patch = new LocalizationPatch(path, Original);
            Assert.AreEqual("No translation", patch.Lookup("ui.fallback", "ru"));
            patch.Save("ui.test", "Add", "Добавить");
            Assert.IsFalse(File.Exists(path));
            patch.Save("ui.test", "Add now", "Добавить сейчас");
            patch.Save("ui.test", "2026-12-30T12:00:00Z", "Первая строка\n«Вторая»");
            patch.Save("ui.fallback", "No translation", "Есть перевод");
            var loaded = new LocalizationPatch(path, Original);
            CollectionAssert.AreEquivalent(new[] { "ui.test", "ui.fallback" }, loaded.Keys);
            Assert.AreEqual("2026-12-30T12:00:00Z", loaded.Lookup("ui.test", "en"));
            Assert.AreEqual("Первая строка\n«Вторая»", loaded.Lookup("ui.test", "ru"));
            Assert.AreEqual("Добавить", loaded.Lookup("ui.duplicate", "ru"));
            Assert.AreEqual("Есть перевод", loaded.Lookup("ui.fallback", "ru"));
            var rows = JObject.Parse(File.ReadAllText(path))["entries"];
            Assert.AreEqual("Add", (string)rows.Single(row => (string)row["key"] == "ui.test")["originalEn"]);
            Assert.IsFalse(loaded.CanUndo);
        }

        [Test]
        public void ResetAndUndoPersistEvenWhenRevertingTheLastChange()
        {
            var patch = new LocalizationPatch(path, Original);
            patch.Save("ui.test", "Add", "Добавить ещё");
            patch.Save("ui.duplicate", "Add more", "Ещё");
            patch.ResetAll();
            Assert.IsEmpty(new LocalizationPatch(path, Original).Keys);
            patch.Undo();
            Assert.AreEqual(2, new LocalizationPatch(path, Original).Keys.Count());
            patch.Save("ui.test", "Add", "Добавить");
            CollectionAssert.AreEqual(new[] { "ui.duplicate" }, patch.Keys);
            patch.Undo();
            Assert.AreEqual("Добавить ещё", patch.Lookup("ui.test", "ru"));
            patch.Undo();
            patch.Undo();
            Assert.IsEmpty(new LocalizationPatch(path, Original).Keys);
            Assert.IsFalse(patch.CanUndo);
        }

        [Test]
        public void ChangedOrMissingTokensCannotBeRemovedInBothLanguages()
        {
            var patch = new LocalizationPatch(path, Original);
            Assert.Throws<InvalidDataException>(() => patch.Save("ui.template", "Score", "Счёт"));
            Assert.Throws<InvalidDataException>(() => patch.Save("ui.template", "Score %d {name}", "%d {name} {name}"));
            Assert.Throws<InvalidDataException>(() => patch.Save("ui.test", "Score", " "));
            Assert.Throws<InvalidDataException>(() => patch.Save("ui.missing", "Score", "Счёт"));
            Assert.IsFalse(patch.CanUndo);
            Assert.IsFalse(File.Exists(path));
            patch.Save("ui.template", "Score %d {name}", "Счёт %d {name}");
            var data = JObject.Parse(File.ReadAllText(path));
            data["entries"][0]["updatedRu"] = "Счёт %d";
            File.WriteAllText(path, data.ToString());
            Assert.Throws<InvalidDataException>(() => new LocalizationPatch(path, Original));
        }

        [Test]
        public void ImportSkipsAcceptedTranslationsAndRejectsConflicts()
        {
            var patch = new LocalizationPatch(path, Original);
            patch.Save("ui.test", "More", "Ещё");
            patch.Save("ui.duplicate", "Another", "Другой");
            string Accepted(string key, string language) =>
                key == "ui.test" ? patch.Lookup(key, language) : Original(key, language);
            CollectionAssert.AreEqual(new[] { "ui.duplicate" }, new LocalizationPatch(path, Accepted).Keys);
            Assert.Throws<InvalidDataException>(() => new LocalizationPatch(path, (key, language) =>
                key == "ui.test" ? "Changed in project" : Original(key, language)));
            Assert.Throws<InvalidDataException>(() => new LocalizationPatch(path, (_, _) => null));
            var data = JObject.Parse(File.ReadAllText(path));
            ((JArray)data["entries"]).Add(data["entries"][0].DeepClone());
            File.WriteAllText(path, data.ToString());
            Assert.Throws<InvalidDataException>(() => new LocalizationPatch(path, Original));
        }

        [Test]
        public void ExternalChangesCannotBeOverwrittenBySaveResetOrUndo()
        {
            var patch = new LocalizationPatch(path, Original);
            patch.Save("ui.test", "More", "Ещё");
            File.WriteAllText(path, "corrupt");
            Assert.Throws<IOException>(() => patch.Save("ui.test", "Other", "Иной"));
            Assert.Throws<IOException>(() => patch.Reset("ui.test"));
            Assert.Throws<IOException>(patch.Undo);
            Assert.IsTrue(patch.CanUndo);
            Assert.AreEqual("Ещё", patch.Lookup("ui.test", "ru"));
            Assert.Throws<InvalidDataException>(() => new LocalizationPatch(path, Original));
            Assert.AreEqual("corrupt", File.ReadAllText(path));
        }
    }
}
