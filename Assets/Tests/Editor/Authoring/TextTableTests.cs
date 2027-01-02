using System.Collections.Generic;
using System.IO;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class TextTableTests
    {
        [TestCase("Cats", "cat", false, true)]
        [TestCase("Cats", "cat", true, false)]
        [TestCase("Bobcat, a CAT!", "cat", true, true)]
        [TestCase("Нарядные ёлки", "ЁЛКИ", true, true)]
        [TestCase("Ёлки", "ёлк", true, false)]
        [TestCase("Мой новый друг!", "НОВЫЙ ДРУГ", true, true)]
        [TestCase("Новый друг пришёл.", "новый дру", true, false)]
        [TestCase("x2 x_key", "x", true, false)]
        [TestCase("a+b", "a+b", true, true)]
        [TestCase("", "", true, true)]
        public void SearchUsesLiteralTextAndWordBoundaries(string value, string query, bool strict, bool expected)
        {
            Assert.AreEqual(expected, TextTable.Matches(value, query, strict));
        }

        [Test]
        public void SortKeepsTiesAndOriginalKeyOrder()
        {
            var table = new TextTable(new JObject { ["z"] = "Bee", ["y"] = "apple", ["x"] = "bee" },
                new JObject { ["z"] = "Я", ["x"] = "А", ["w"] = "Б" });
            var keys = new List<string> { "z", "y", "x" };
            table.Sort(keys, false, false);
            CollectionAssert.AreEqual(new[] { "y", "z", "x" }, keys);
            table.Sort(keys, false, true);
            CollectionAssert.AreEqual(new[] { "z", "x", "y" }, keys);
            keys = new List<string> { "z", "w", "x" };
            table.Sort(keys, true, false);
            CollectionAssert.AreEqual(new[] { "x", "w", "z" }, keys);
            CollectionAssert.AreEqual(new[] { "z", "y", "x", "w" }, table.Keys);
        }

        [Test]
        public void ReplacementUsesExactOppositeTextAcrossAllRowsInBothDirections()
        {
            var en = new JObject { ["a"] = "Yes", ["b"] = "yes", ["c"] = "Yes" };
            var ru = new JObject { ["a"] = "Да", ["b"] = "Да", ["c"] = "Ага" };
            var table = new TextTable(en, ru);
            Assert.AreEqual(2, table.Apply(new[] { "c" }, true, new[] { "Точно" }, true));
            Assert.AreEqual("Точно", (string)ru["a"]);
            Assert.AreEqual("Да", (string)ru["b"]);
            Assert.AreEqual(2, table.Apply(new[] { "a" }, false, new[] { "Sure" }, true));
            Assert.AreEqual("Sure", (string)en["c"]);
            Assert.AreEqual("yes", (string)en["b"]);
            Assert.AreEqual(0, table.Apply(new[] { "a" }, false, new[] { "Sure" }, true));
            Assert.AreEqual(2, table.Revision);
            Assert.IsTrue(table.Dirty);
            table.Validate();
            table.MarkSaved();
            Assert.IsFalse(table.Dirty);
        }

        [Test]
        public void FailedBatchIsAtomicAndEmptySourcesDoNotLinkUnrelatedRows()
        {
            var en = new JObject { ["a"] = "Open", ["b"] = "Open", ["c"] = "", ["d"] = "" };
            var ru = new JObject { ["a"] = "Открыть", ["b"] = "Открыто", ["c"] = "Три", ["d"] = "Четыре" };
            var table = new TextTable(en, ru);
            string[] keys = { "a", "b" };
            Assert.Throws<InvalidDataException>(() => table.Apply(keys, true, new[] { "А", "Б" }, true));
            Assert.Throws<InvalidDataException>(() => table.Apply(keys, true, new[] { "А" }, false));
            Assert.Throws<InvalidDataException>(() => table.Apply(new[] { "a", "missing" }, true, new[] { "А", "Б" }, false));
            Assert.AreEqual("Открыть", (string)ru["a"]);
            Assert.IsFalse(table.Dirty);
            Assert.AreEqual(0, table.Revision);
            Assert.AreEqual(1, table.Apply(new[] { "c" }, true, new[] { "Один" }, true));
            Assert.AreEqual("Четыре", (string)ru["d"]);
        }

        [Test]
        public void RevertingRestoresMissingLanguageAndOriginalTokensAreRequired()
        {
            var en = new JObject { ["a"] = "Score {0}", ["b"] = "Fallback" };
            var ru = new JObject { ["a"] = "Счёт {0}" };
            var table = new TextTable(en, ru);
            table.Apply(new[] { "b" }, true, new[] { "Перевод" }, false);
            table.Apply(new[] { "b" }, true, new[] { "" }, false);
            Assert.IsNull(ru["b"]);
            Assert.IsFalse(table.Dirty);
            table.Apply(new[] { "a" }, false, new[] { "Score" }, false);
            table.Apply(new[] { "a" }, true, new[] { "Счёт" }, false);
            Assert.Throws<InvalidDataException>(table.Validate);
            table.Apply(new[] { "a" }, false, new[] { "Score {0}" }, false);
            table.Apply(new[] { "a" }, true, new[] { "Счёт {0}" }, false);
            Assert.IsFalse(table.Dirty);
        }

        [Test]
        public void NewKeyRequiresBothLanguagesAndMatchingPlaceholders()
        {
            var table = new TextTable(new JObject(), new JObject());
            Assert.Throws<InvalidDataException>(() => table.Add("a b"));
            table.Add("a");
            table.Add("a");
            Assert.AreEqual(1, table.Keys.Count);
            Assert.IsTrue(table.Dirty);
            table.Apply(new[] { "a" }, false, new[] { "Score %d" }, false);
            Assert.Throws<InvalidDataException>(table.Validate);
            table.Apply(new[] { "a" }, true, new[] { "Счёт" }, false);
            Assert.Throws<InvalidDataException>(table.Validate);
            table.Apply(new[] { "a" }, true, new[] { "Счёт %d" }, false);
            table.Validate();
        }

        [Test]
        public void CutNeverEmptiesTranslationsOutsideTheSelection()
        {
            var en = new JObject { ["a"] = "One", ["b"] = "One" };
            var ru = new JObject { ["a"] = "Один", ["b"] = "Одна" };
            var table = new TextTable(en, ru);
            Assert.AreEqual(1, table.Apply(new[] { "a" }, true, new string[1], true));
            Assert.AreEqual("Одна", table.Get("b", true));
            Assert.AreEqual(2, table.Apply(new[] { "a" }, true, new[] { "Единица" }, true));
            Assert.AreEqual("Единица", table.Get("b", true));
        }

        [Test]
        public void ClipboardKeepsCellBreaksEmptyRowsAndOrder()
        {
            string[] lines = { "", "One", "Строка\r\nвторая", "", "\"quote\"", " \t ", "A\nB", "" };
            CollectionAssert.AreEqual(lines, TextTable.Paste(TextTable.Copy(lines)));
            Assert.AreEqual("Один\nДва", TextTable.Copy(new[] { "Один", "Два" }));
            CollectionAssert.AreEqual(new[] { "Один", "", "Три", "" }, TextTable.Paste("Один\r\n\r\nТри\n"));
            CollectionAssert.AreEqual(new[] { "a", "b\nc" }, TextTable.Paste("a\r\"b\nc\""));
        }
    }
}
