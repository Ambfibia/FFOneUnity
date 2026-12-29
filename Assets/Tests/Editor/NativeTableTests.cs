using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class NativeTableTests
    {
        const string Xdt = "data/tables/xdt.json";
        const string Local = "data/tutorial/example.json";

        static void WithTable(string identity, string json, Action<NativeTable, NativeDataDocument.RowReader> test)
        {
            var document = ScriptableObject.CreateInstance<NativeDataDocument>();
            try
            {
                document.Identity = identity;
                document.Import(json);
                test(new NativeTable(document), new NativeDataDocument.RowReader(document));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(document);
            }
        }

        [TestCase("Npc", "m_iNpcNumber", "m_iNpcName")]
        [TestCase("Nano", "m_iNanoNumber", "m_iNanoName")]
        [TestCase("NanoTune", "m_iTuneNumber", "m_iTuneName")]
        [TestCase("Mission", "m_iHTaskID", "m_iHMissionName")]
        [TestCase("Item", "m_iItemNumber", "m_iItemName")]
        [TestCase("Skill", "m_iSkillNumber", "m_iSkillNumber")]
        public void XdtRowsUseLinkedNamesAndKeepSearchableFields(string section, string id, string name)
        {
            // The row position, entity ID and name index are independent except for skills.
            int number = id == name ? 1 : 42;
            string label = section == "Mission" ? "m_pstrNameString" : "m_strName";
            var data = new JObject { [id] = number, ["code"] = "visible", ["nested"] = new JArray("hidden") };
            if (id != name) data[name] = 1;
            var group = new JObject
            {
                [$"m_p{section}Data"] = new JArray(data),
                [$"m_p{section}StringData"] = new JArray(new JObject { [label] = "Other" }, new JObject { [label] = "Имя" })
            };
            WithTable(Xdt, new JObject { ["owner"] = group }.ToString(), (table, reader) =>
            {
                int owner = reader.Child(0, "owner");
                int rows = reader.Child(owner, $"m_p{section}Data");
                var row = table.Rows(rows, owner).Single();
                Assert.That(row.Title, Does.StartWith(number.ToString()));
                Assert.That(row.Title, Does.Contain("Имя"));
                Assert.That(row.Search, Does.Contain("[0]"));
                Assert.That(row.Search, Does.Contain(id));
                Assert.That(row.Search, Does.Contain("visible"));
                Assert.That(row.Search, Does.Not.Contain("hidden"));
                Assert.That(table.Field((int)row.Value, id), Is.EqualTo(number.ToString()));
            });
        }

        [Test]
        public void SharedXdtCannotBeOverwrittenThroughGenericEdits()
        {
            const string source = "{\"m_pNpcData\":[{\"m_iNpcNumber\":646,\"m_iNpcName\":999}],\"m_pNpcStringData\":[]}";
            WithTable(Xdt, source, (table, reader) =>
            {
                var row = table.Rows(reader.Child(0, "m_pNpcData"), 0).Single();
                Assert.That(row.Title, Does.StartWith("646"));
                int index = reader.Child((int)row.Value, "m_iNpcNumber");
                Assert.Throws<InvalidOperationException>(() => table.Edit(index, "647"));
                Assert.That(table.Modified, Is.False);
                table.Apply();
                Assert.That(table.Document.ToJson(), Is.EqualTo(source));
            });
        }

        [Test]
        public void LocalRowsShowTheirIdAndLabelBeforeCategory()
        {
            const string data = "[{\"category\":\"face\",\"id\":12,\"label\":\"THICK BROW\"}]";
            WithTable(Local, data, (table, _) =>
            {
                var row = table.Rows(0, -1).Single();
                Assert.That(row.Title, Does.StartWith("12").And.Contain("THICK BROW"));
                Assert.That(row.Search, Does.Contain("face").And.Contain("[0]"));
            });
        }

        [Test]
        public void EditingPreservesExactNumbersStringsAndBooleanTypes()
        {
            const string source = "[{\"id\":1,\"amount\":2,\"name\":\"old\",\"active\":false,\"untouched\":-0}]";
            WithTable(Local, source, (table, reader) =>
            {
                int row = reader.Children(0).Single();
                table.Edit(reader.Child(row, "id"), "18446744073709551615");
                table.Edit(reader.Child(row, "amount"), "-1.234567890123456789012345678900e-29");
                table.Edit(reader.Child(row, "name"), "  Имя  с пробелами\r\n\t ");
                table.Edit(reader.Child(row, "active"), "true");
                Assert.That(table.Modified, Is.True);
                Assert.That(table.Rows(0, -1).Single().Search, Does.Contain("Имя  с пробелами"));
                Assert.That(table.Document.ToJson(), Is.EqualTo(source));
                table.Apply();
                Assert.That(table.Modified, Is.False);
                Assert.That(table.Document.ToJson(), Is.EqualTo(
                    "[{\"id\":18446744073709551615,\"amount\":-1.234567890123456789012345678900e-29," +
                    "\"name\":\"  Имя  с пробелами\\r\\n\\t \",\"active\":true,\"untouched\":-0}]"));
            });
        }

        [TestCase("count", "01")]
        [TestCase("count", "true")]
        [TestCase("active", "1")]
        [TestCase("active", "False")]
        public void InvalidEditLeavesAllChangesPendingUntilCorrected(string key, string invalid)
        {
            const string source = "{\"name\":\"old\",\"count\":1,\"active\":true}";
            WithTable(Local, source, (table, reader) =>
            {
                table.Edit(reader.Child(0, "name"), "new");
                int index = reader.Child(0, key);
                table.Edit(index, invalid);
                Assert.Throws<InvalidDataException>(() => table.Apply());
                Assert.That(table.Document.ToJson(), Is.EqualTo(source));
                Assert.That(table.Modified, Is.True);
                Assert.That(table.Field(0, "name"), Is.EqualTo("new"));
                Assert.That(table.Value(index), Is.EqualTo(invalid));
                table.Edit(index, reader.Nodes[index].Value);
                table.Apply();
                Assert.That(table.Document.ToJson(), Is.EqualTo("{\"name\":\"new\",\"count\":1,\"active\":true}"));
                Assert.That(table.Modified, Is.False);
            });
        }
    }
}
