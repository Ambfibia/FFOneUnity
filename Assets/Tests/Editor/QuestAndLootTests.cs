using System;
using System.IO;
using System.Linq;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FFOne.Tests
{
    public sealed class QuestAndLootTests
    {
        QuestLookups names;
        QuestData quests;
        LootData loot;
        JObject drops;

        [SetUp]
        public void SetUp()
        {
            var xdt = JObject.Parse(@"{
                'm_pNpcTable': {
                    'm_pNpcData': [
                        {'m_iNpcNumber':3, 'm_iNpcName':1, 'm_iTeam':1, 'm_iNpcType':3},
                        {'m_iNpcNumber':7, 'm_iNpcName':2, 'm_iTeam':2, 'm_iNpcType':0},
                        {'m_iNpcNumber':8, 'm_iNpcName':2, 'm_iTeam':1, 'm_iNpcType':111, 'm_iHNpc':0}
                    ],
                    'm_pNpcStringData': [{},{'m_strName':'Alex'},{'m_strName':'Blob'}]
                },
                'm_pNanoTable': {'m_pNanoData':[], 'm_pNanoStringData':[]}
            }");
            foreach (var section in QuestLookups.Sections.Where(s => s.EndsWith("ItemTable")))
            {
                xdt[section] = JObject.Parse(@"{
                    'm_pItemData':[{'m_iItemNumber':28,'m_iItemName':1,'m_iRarity':2}],
                    'm_pItemStringData':[{}, {'m_strName':'Prize'}]
                }");
            }
            names = new QuestLookups(xdt);
            quests = new QuestData(JObject.Parse(@"{
                'm_pMissionData':[{
                    'm_iHTaskID':0, 'm_iHMissionID':0, 'm_iSUOutgoingTask':0, 'm_iFOutgoingTask':0,
                    'm_iSUReward':0, 'm_iHNPCID':0, 'm_iHJournalNPCID':0, 'm_iHTerminatorNPCID':0,
                    'm_iSTGrantWayPoint':0, 'm_iCSUDEFNPCID':0, 'm_iCTRReqLvMin':0,
                    'm_iSTGrantTimer':0, 'm_iCSUCheckTimer':0, 'm_iCSTReqMission':[0,0],
                    'm_iCSUEnemyID':[0,0,0], 'm_iCSUItemNumNeeded':[0,0,0], 'm_iCSUNumToKill':[0,0,0],
                    'm_iSTItemDropRate':[0,0,0], 'm_iSUItem':[0,0,0], 'm_iFItemID':[0,0,0], 'm_iDelItemID':[0,0,0,0],
                    'm_iCSUItemID':[0,0,0], 'm_iSTItemID':[0,0,0], 'm_iCSTRReqNano':[0,0,0,0,0]
                }],
                'm_pRewardData':[{
                    'm_iMissionRewardID':0, 'm_iCash':0, 'm_iFusionMatter':0,
                    'm_iMissionRewarItemType':[0,0,0,0], 'm_iMissionRewardItemID':[0,0,0,0]
                }],
                'm_pMissionStringData':[{'m_pstrNameString':''}], 'm_pJournalData':[{'m_iDetailedTaskDesc':0}]
            }"));
            drops = JObject.Parse(@"{
                'Mobs':{'0':{'MobID':7,'MobDropID':42}},
                'MobDrops':{'2':{'MobDropID':42,'CrateDropChanceID':0,'CrateDropTypeID':0,'MiscDropChanceID':0,'MiscDropTypeID':0}},
                'CrateDropChances':{'0':{'CrateDropChanceID':0,'DropChance':1,'DropChanceTotal':3,'CrateTypeDropWeights':[1]}},
                'CrateDropTypes':{'0':{'CrateDropTypeID':0,'CrateIDs':[28]}},
                'Crates':{'0':{'CrateID':28,'ItemSetID':0,'RarityWeightID':0}},
                'RarityWeights':{'0':{'RarityWeightID':0,'Weights':[0,1,0,0]}},
                'ItemSets':{'0':{
                    'ItemSetID':0,'ItemReferenceIDs':[12],'DefaultItemWeight':1,'IgnoreRarity':false,
                    'IgnoreGender':false,'AlterGenderMap':{},'AlterRarityMap':{},'AlterItemWeightMap':{}
                }},
                'ItemReferences':{'0':{'ItemReferenceID':12,'Type':0,'ItemID':28}},
                'MiscDropTypes':{'0':{'MiscDropTypeID':0,'TaroAmount':0,'FMAmount':0,'BoostAmount':0,'PotionAmount':0}},
                'MiscDropChances':{'0':{
                    'MiscDropChanceID':0,'TaroDropChance':0,'TaroDropChanceTotal':1,
                    'FMDropChance':0,'FMDropChanceTotal':1,'BoostDropChance':0,'BoostDropChanceTotal':1,
                    'PotionDropChance':0,'PotionDropChanceTotal':1
                }},
                'NanoCapsules':[], 'Events':{}, 'Racing':{}
            }");
            loot = new LootData(drops);
        }

        [Test]
        public void AppendPreservesOrderAndLinksOnlyTheRequestedMission()
        {
            var sentinel = quests.Tasks[0].DeepClone();
            var first = quests.AppendTask();
            var unrelated = quests.AppendTask();
            var next = quests.AppendTask(first);
            first["m_iHNPCID"] = 3;
            unrelated["m_iHNPCID"] = 3;
            foreach (var row in new[] { first, next, unrelated }) row["m_iHTerminatorNPCID"] = 3;
            Assert.AreSame(unrelated, quests.Tasks[2]);
            Assert.AreSame(next, quests.Tasks.Last);
            Assert.IsTrue(JToken.DeepEquals(sentinel, quests.Tasks[0]));
            Assert.AreEqual(QuestData.TaskId(next), (int)first["m_iSUOutgoingTask"]);
            Assert.AreEqual(QuestData.MissionId(next), QuestData.MissionId(first));
            Assert.AreEqual((int)first["m_iHMissionName"], (int)next["m_iHMissionName"]);
            Assert.AreNotEqual((int)first["m_iSTJournalIDAdd"], (int)next["m_iSTJournalIDAdd"]);
            Assert.Throws<InvalidOperationException>(() => quests.AppendTask(first));
            quests.Validate(names);
            first["m_iSUOutgoingTask"] = QuestData.TaskId(unrelated);
            Assert.Throws<InvalidDataException>(() => quests.Validate(names));
        }

        [Test]
        public void ForkedRewardPreservesSharedSlotsAndChecksTheTypeAndIdPair()
        {
            var task = quests.AppendTask();
            task["m_iHTerminatorNPCID"] = 3;
            Assert.Throws<InvalidDataException>(() => quests.Validate(names));
            task["m_iHNPCID"] = 3;
            quests.ForkReward(task);
            quests.RewardById[1]["m_iMissionRewardItemID"][0] = 28;
            quests.ForkReward(task);
            quests.RewardById[2]["m_iCash"] = 50;
            Assert.AreEqual(0, (int)quests.RewardById[1]["m_iCash"]);
            Assert.AreEqual(0, (int)quests.RewardById[0]["m_iMissionRewardItemID"][0]);
            quests.Validate(names);
            quests.RewardById[2]["m_iMissionRewardItemID"][0] = 99;
            Assert.Throws<InvalidDataException>(() => quests.Validate(names));
        }

        [Test]
        public void DefeatStageRequiresAnEnemyAndARepresentableDropRate()
        {
            var task = quests.AppendTask();
            task["m_iHNPCID"] = 3;
            task["m_iHTaskType"] = 5;
            Assert.Throws<InvalidDataException>(() => quests.Validate(names));
            task["m_iCSUEnemyID"][0] = 7;
            task["m_iSTItemDropRate"][0] = 400;
            quests.Validate(names);
            task["m_iSTItemDropRate"][0] = short.MaxValue + 1;
            Assert.Throws<InvalidDataException>(() => quests.Validate(names));
        }

        [Test]
        public void NpcAndItemChoicesUseTheActualStringIndices()
        {
            Assert.AreEqual("Alex", names.Npcs[3]);
            Assert.AreEqual("Prize", names.ItemName(0, 28));
            CollectionAssert.AreEquivalent(new[] { 3 }, names.Speakers);
            CollectionAssert.AreEquivalent(new[] { 7 }, names.Hostiles);
        }

        [Test]
        public void CopyPreservesSparseStorageKeysAndSeparatesSharedRules()
        {
            var original = loot.Linked(loot["Mobs"][7], "MobDrops");
            var copy = loot.Copy("MobDrops", original);
            Assert.AreSame(copy, drops["MobDrops"]["3"]);
            Assert.AreEqual(43, (int)copy["MobDropID"]);
            Assert.AreSame(original, loot.Linked(loot["Mobs"][7], "MobDrops"));
            loot["Mobs"][7]["MobDropID"] = 43;
            Assert.AreSame(copy, loot.Linked(loot["Mobs"][7], "MobDrops"));
            Assert.Throws<InvalidDataException>(() => loot.Copy("MobDrops", copy, 42));
            loot.Validate(names);
        }

        [Test]
        public void InvalidOddsAndMismatchedCrateWeightsCannotBePublished()
        {
            loot.Validate(names);
            var chance = loot["CrateDropChances"][0];
            chance["DropChanceTotal"] = 0;
            Assert.Throws<InvalidDataException>(() => loot.Validate(names));
            chance["DropChanceTotal"] = 3;
            chance["CrateTypeDropWeights"] = new JArray(1, 1);
            Assert.Throws<InvalidDataException>(() => loot.Validate(names));
            Assert.Throws<InvalidDataException>(() => LootData.CheckWeights(new JArray(0, 0), "tiers"));
            Assert.Throws<InvalidDataException>(() => LootData.CheckWeights(new JArray(int.MaxValue, 1), "tiers"));
        }

        [Test]
        public void EveryCrateNeedsEligibleItemsForBothGendersAndAReachableTier()
        {
            var set = loot["ItemSets"][0];
            set["AlterGenderMap"]["12"] = 2;
            Assert.Throws<InvalidDataException>(() => loot.Validate(names));
            set["IgnoreGender"] = true;
            loot.Validate(names);
            set["AlterRarityMap"]["12"] = 3;
            Assert.Throws<InvalidDataException>(() => loot.Validate(names));
            set["AlterRarityMap"]["12"] = 0;
            loot.Validate(names);
            set["AlterItemWeightMap"]["12"] = 0;
            Assert.Throws<InvalidDataException>(() => loot.Validate(names));
        }

        [Test]
        public void SingleDropEditPreservesInlineCapsulesEscapesAndTrailingWhitespace()
        {
            const string original = "{\r\n    \"NanoCapsules\": [\r\n        { \"CrateID\": 2294, \"Nano\": 45 }\r\n    ],\r\n" +
                "    \"0\": {\"name\": \"\\u0041, B\", \"x\": 1.2300, \"weight\" : 25}\r\n}  \r\n\r\n";
            var edit = JObject.Parse(original);
            edit["0"]["weight"] = 40;
            Assert.AreEqual(original.Replace("25}", "40}"), ServerJson.Format(original, edit));
            ((JArray)edit["NanoCapsules"]).Add(new JObject { ["CrateID"] = 2295, ["Nano"] = 46 });
            string formatted = ServerJson.Format(original, edit);
            StringAssert.Contains("45 },\r\n        { \"CrateID\": 2295, \"Nano\": 46 }", formatted);
            Assert.IsTrue(JToken.DeepEquals(edit, JObject.Parse(formatted)));
        }

        [TestCase("0")]
        [TestCase("2")]
        [TestCase("7")]
        public void PlacementRemovalAndAdditionPreserveFractionalCoordinates(string remove)
        {
            const string original = "{\n  \"NPCs\": {\n    \"0\": {\"iX\": 0},\n    \"2\": {\"iX\": 2.00},\n" +
                "    \"7\": {\"iX\": 7.00}\n  },\n  \"keep\": -10468.999481201172\n}";
            var edit = JObject.Parse(original);
            ((JObject)edit["NPCs"]).Remove(remove);
            edit["NPCs"]["9"] = new JObject { ["iX"] = 9 };
            string formatted = ServerJson.Format(original, edit);
            Assert.IsTrue(JToken.DeepEquals(edit, JObject.Parse(formatted)));
            StringAssert.Contains(remove == "2" ? "\"7\": {\"iX\": 7.00}" : "\"2\": {\"iX\": 2.00}", formatted);
            StringAssert.Contains("    \"9\": {\n      \"iX\": 9\n    }", formatted);
            StringAssert.EndsWith("\"keep\": -10468.999481201172\n}", formatted);
        }

        [Test]
        public void ReorderedPropertiesRoundTripWithTheOriginalIndent()
        {
            const string original = "{\n    \"first\": 1,\n    \"last\": 2\n}\n";
            var edit = JObject.Parse(original);
            edit.Property("first").Remove();
            edit["first"] = 1;
            Assert.AreEqual("{\n    \"last\": 2,\n    \"first\": 1\n}\n", ServerJson.Format(original, edit));
        }
    }
}
