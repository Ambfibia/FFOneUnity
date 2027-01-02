using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using FFOne.Editor;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class TextLanguageToolsTests
    {
        [Test]
        public void TranslationProtectsPlaceholdersAndLiteralMarkupInEachRow()
        {
            const string line = "Hello {name} & {name}!\n%s <ID> %02d";
            var request = TextLanguageTools.TranslationRequests(new[] { line, "Next" }, false).Single();
            Assert.AreEqual("en", (string)request["source"]);
            Assert.AreEqual("ru", (string)request["target"]);
            Assert.AreEqual("html", (string)request["format"]);
            var rows = (JArray)request["q"];
            Assert.AreEqual(2, rows.Count);
            Assert.AreEqual("Next", (string)rows[1]);
            string html = (string)rows[0];
            StringAssert.Contains("notranslate\">{name}</span>", html);
            StringAssert.Contains("&lt;ID&gt;", html);
            StringAssert.Contains("<br>", html);
            Assert.AreEqual(line.Replace("Hello", "Привет"),
                TextLanguageTools.Decode(line, html.Replace("Hello", "Привет"), 1));
            Assert.Throws<InvalidDataException>(() => TextLanguageTools.Decode(line, html.Replace("%02d", ""), 1));
            Assert.Throws<InvalidDataException>(() => TextLanguageTools.Decode(line, html.Replace("<br>", ""), 1));
        }

        [Test]
        public void TranslationCapsSelectionAndSplitsLargeRussianRequestsWithoutReordering()
        {
            var lines = Enumerable.Range(1, 100).Select(i => i + new string('я', 1000)).ToArray();
            var requests = TextLanguageTools.TranslationRequests(lines, true);
            Assert.Greater(requests.Count, 1);
            foreach (var request in requests)
            {
                Assert.AreEqual("ru", (string)request["source"]);
                Assert.AreEqual("en", (string)request["target"]);
                Assert.Less(Encoding.UTF8.GetByteCount(request.ToString(Formatting.None)), 100000);
            }
            CollectionAssert.AreEqual(lines, requests.SelectMany(request => request["q"].Values<string>()));
            Assert.Throws<InvalidOperationException>(() => TextLanguageTools.TranslationRequests(lines.Append("101").ToArray(), true));
            Assert.Throws<InvalidOperationException>(() => TextLanguageTools.TranslationRequests(Array.Empty<string>(), true));
            Assert.Throws<InvalidOperationException>(() => TextLanguageTools.TranslationRequests(new[] { "Name", " " }, false));
        }

        [Test]
        public void ProofreadingShowsSourceFragmentsAndReplacementChoices()
        {
            var response = JObject.Parse(@"{
                'matches': [
                    {'offset': 0, 'length': 5, 'message': 'Опечатка', 'replacements': [{'value':'Привет'}]},
                    {'offset': 5, 'length': 0, 'message': 'Поставьте запятую', 'replacements': [{'value':','}]}
                ]
            }");
            string notes = TextLanguageTools.Suggestions("Првет мир", response);
            StringAssert.Contains("«Првет»", notes);
            StringAssert.Contains("«Привет»", notes);
            StringAssert.Contains("Поставьте запятую", notes);
            StringAssert.Contains("Символ 6", notes);
            Assert.Throws<InvalidDataException>(() => TextLanguageTools.Suggestions("abc", response));
            Assert.Throws<InvalidDataException>(() => TextLanguageTools.Suggestions("abc", new JObject()));
        }

        [Test]
        public void CancellationIsCheckedBeforeReadingCredentialsOrSendingText()
        {
            var token = new CancellationToken(true);
            Assert.IsTrue(TextLanguageTools.TranslateAsync(new[] { "Hello" }, false, token).IsCanceled);
            Assert.IsTrue(TextLanguageTools.CheckAsync("Привет", true, token).IsCanceled);
        }
    }
}
