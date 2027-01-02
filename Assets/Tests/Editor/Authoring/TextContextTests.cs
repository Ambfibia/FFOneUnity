using System.Collections.Generic;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class TextContextTests
    {
        const string Ben = "content.npc.732.name";
        const string Agent = "content.npc.704.name";
        const string Bark = "content.tabledata.npc.npc_barker.194.str_comment";
        const string Title = "content.mission.task.14.title";
        const string Summary = "content.mission.task.65.mission_summary";
        const string Letter = "content.tabledata.mission.mission_string.4638.str_name_string";
        const string Start = "content.tabledata.mission.mission_string.86.str_name_string";
        const string Bubble = "content.tabledata.mission.mission_string.96.str_name_string";
        const string Reaction = "content.tabledata.mission.mission_string.97.str_name_string";
        const string Helmet = "content.tabledata.hat_item.item_string.72.str_name";
        const string Detail = "content.tabledata.hat_item.item_string.72.str_comment";
        const string Other = "content.mission.task.2248.title";
        const string HandIn = "content.mission.task.2253.completion_description";
        const string Trousers = "content.tabledata.pants_item.item_string.386.str_name";
        const string Tutorial = "content.tutorial.scene.2.16";
        JObject russian;
        TextContext context;

        [OneTimeSetUp]
        public void ReadPublishedLinksWithSmallDraft()
        {
            var english = new JObject
            {
                [Ben] = "Ben", [Bark] = "Bark", [Agent] = "Numbuh Two", [Title] = "Gear Up",
                [Summary] = "Done", [Letter] = "Letter", [Start] = "Start", [Bubble] = "Bubble",
                [Helmet] = "Helmet", [Detail] = "Description", [Other] = "Other mission",
                [Trousers] = "Trousers", [Tutorial] = "BEN: Look!", [Reaction] = "Jetaboots!", [HandIn] = "Thanks!"
            };
            russian = new JObject { [Ben] = "Бен", [Title] = "Снаряжение" };
            context = new TextContext(english, russian);
        }

        HashSet<string> Search(bool quest, string query) => context.Search(quest, query, value => value == query);

        [Test]
        public void MissionIncludesAllStagesContactsMailAndReward()
        {
            var keys = Search(true, "26");
            CollectionAssert.IsSubsetOf(new[] { Title, Summary, Agent, Ben, Start, Letter, Bubble, Helmet, Detail, Reaction }, keys);
            CollectionAssert.AreEquivalent(keys, Search(true, "Gear Up"));
            CollectionAssert.AreEquivalent(keys, Search(true, "Снаряжение"));
            CollectionAssert.DoesNotContain(keys, Other);
            CollectionAssert.DoesNotContain(keys, Bark);
            CollectionAssert.DoesNotContain(keys, Trousers);
            CollectionAssert.Contains(Search(true, ""), Other);
        }

        [Test]
        public void SenderMatchesOwnLinesAndEditedName()
        {
            var keys = Search(false, "732");
            CollectionAssert.IsSubsetOf(new[] { Ben, Letter, Bark, Start, Tutorial }, keys);
            CollectionAssert.DoesNotContain(keys, Bubble);
            CollectionAssert.AreEquivalent(keys, Search(false, "Ben"));
            CollectionAssert.AreEquivalent(keys, Search(false, "Бен"));
            Assert.IsEmpty(Search(false, "73"));
            try
            {
                russian[Ben] = "Другое имя";
                Assert.IsEmpty(Search(false, "Бен"));
                CollectionAssert.AreEquivalent(keys, Search(false, "Другое имя"));
            }
            finally { russian[Ben] = "Бен"; }
        }

        [Test]
        public void IntermediateContactDoesNotOwnMissionCompletionText()
        {
            CollectionAssert.Contains(Search(false, "2672"), HandIn);
            CollectionAssert.DoesNotContain(Search(false, "2673"), HandIn);
        }

        [Test]
        public void SharedReactionUsesPortraitOnlyForAnIdentifiedSpeaker()
        {
            CollectionAssert.Contains(Search(false, "651"), Reaction);
            Assert.AreEqual("hnpcicon_36", context.Icon(Reaction, true).image.name);
            Assert.AreEqual("НПС", context.Icon(Reaction).label);
            Search(false, "");
            Assert.AreEqual("НПС", context.Icon(Reaction, true).label);
        }

        [Test]
        public void IconsFollowSpeakerAndItemNameIndex()
        {
            Assert.AreEqual("ГГ", context.Icon(Summary).label);
            Assert.AreEqual("npcicon_68", context.Icon(Ben).image.name);
            Assert.AreSame(context.Icon(Ben).image, context.Icon(Letter).image);
            Assert.AreSame(context.Icon(Agent).image, context.Icon(Bubble).image);
            Assert.AreEqual("cosicon_791", context.Icon(Helmet).image.name);
            Assert.AreSame(context.Icon(Helmet).image, context.Icon(Detail).image);
            // Pants ID 385 refers to text row 386.
            Assert.AreEqual("cosicon_1034", context.Icon(Trousers).image.name);
        }
    }
}
